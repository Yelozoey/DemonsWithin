"""Train a low-rank continuation on the last Qwen FFN.

Replay the previous adapter on frozen, teacher-forced branch activations. Fit
only the extra FFN directions needed to separate competing *complete replies*.
The adapter is exported as ordinary GGUF. No runtime scoring or logit bias.
"""
import argparse
from collections import Counter
import json
from pathlib import Path
import numpy as np

from corpus import BLOCK, DODGE, DOUBLE, digest
from fit import BASE_HASH, captured, Data, normalize
from fit_pressure import task_tokens
from gguf_weights import projection, read_params, export_lora
from worker import load


def correction(scores, labels, margin):
    """Minimum L2 adjustment so that each target beats every rival by margin.

    Pool rivals with the target in descending order until the next rival
    already lies below the fitted threshold. Masked tokens are never changed.
    """
    if not np.isfinite(margin) or margin<=0 or len(scores)!=len(labels):
        raise ValueError("bad margin or labels")
    idx=np.arange(len(labels))
    prior=scores[idx,labels].copy()
    if not np.isfinite(scores).all() or np.any(prior < -1e6):
        raise ValueError("invalid logits")
    rivals=scores.copy()
    rivals[idx,labels]=-1e8
    level=prior.copy()
    for i,top in enumerate(np.sort(rivals,axis=1)[:,::-1].T):
        step=np.maximum(0.,top+margin-level)
        if not np.any(step):
            break
        level+=step/(i+2)
    result=np.minimum(0.,level[:,None]-margin-rivals)
    result[idx,labels]=level-prior
    return result


def project(weights,seen,chosen):
    """Unit response for the chosen token, zero for other train-time labels."""
    if not chosen or not set(chosen).issubset(seen):
        raise ValueError("missing margin directions")
    h=weights[seen].astype(np.float64)
    desired=np.eye(len(seen))[:,[seen.index(t) for t in chosen]]
    result=np.linalg.lstsq(h,desired,rcond=1e-8)[0]
    if np.max(np.abs(h@result-desired))>1e-5:
        raise ValueError("unsatisfied output directions")
    return result


def learn_features(x,y,penalty):
    if not (penalty > 0 and len(x)>0 and np.isfinite(x).all() and np.isfinite(y).all()):
        raise ValueError("invalid ridge fit")
    gram=x@x.T
    gram.flat[::len(gram)+1]+=penalty*np.trace(gram)/len(gram)
    return np.linalg.solve(gram,y).T@x


def tasks(raw,lookup):
    # Use branch tokens discovered only in training prompts. A comparison
    # between guard and sidestep has a different prefix from choosing to
    # imitate or punish. Preserve the unrelated vocabulary in both updates.
    pair=set(task_tokens(raw))
    tokens={int(ids[0]) for row,ids,*_ in raw if DOUBLE in row["facts"]}-pair
    actions={int(ids[0]) for row,ids,*_ in raw if DOUBLE in row["facts"]
             and row["target"] in (BLOCK,DODGE)}-pair
    if len(actions)!=1 or len(tokens)<3:
        raise ValueError("missing competing attack or defense targets")
    root=next(iter(actions))
    named=[]
    for name,targets in (("choice",tokens),("defense",pair)):
        indices=[]
        for j,(row,ids,*_) in enumerate(raw):
            candidates=set(map(int,ids))
            if name=="defense":
                if candidates==pair:
                    indices.append(j)
            elif candidates&targets:
                # All affected turns with the new choices are learned.
                # Anchor older menus not offering the defensive answer.
                if root in candidates or j%4==0:
                    indices.append(j)
        named.append((name,[lookup[t] for t in sorted(targets)],np.asarray(indices)))
    return named


def solve(data,indices,targets,a,b,mode,strength,margins):
    sub=data.x[indices]
    state=data.z[indices]+(sub@a.T)@b.T
    norm,scale=normalize(state,data.eps)
    original=(data.base[indices]+(norm-data.base_features[indices])@data.w.T).astype(np.float64)
    labels=data.labels[indices]
    x=sub.astype(np.float64)*scale
    rows=[data.rows[j] for j in indices]
    # Include old observations as anchors. Emphasize fresh observations and
    # equal-menu contrasts so a constant preference cannot solve the task.
    double=np.asarray([DOUBLE in r["facts"] for r in rows])
    direct=np.asarray([r["kind"]=="observed" for r in rows])
    weights=(1.+double.astype(float))*(1.+direct.astype(float)*.25)
    x*=weights[:,None]
    yy=[]
    for margin in margins:
        adjusted=correction(original,labels,margin)
        y=adjusted[:,targets]
        if mode=="protect":
            y[~double]=0.
        elif mode=="replay":
            # Rehearse old mistakes at a smaller margin. Do not let
            # high-margin new examples unlearn earlier decisions.
            y[~double]=correction(original[~double],labels[~double],2.)[:,targets]
        else:
            raise ValueError("unknown training mode")
        yy.append(y*weights[:,None])
    trained=learn_features(x,np.concatenate(yy,axis=1),strength)
    return list(np.split(trained.astype("f"),len(margins),axis=0))


def diagnostics(data,a,b,items,prior):
    stats=data.eval(a,b)
    state=data.z+(data.x@a.T)@b.T
    new=normalize(state,data.eps)[0]
    logits=data.base+(new-data.base_features)@data.w.T
    good=np.ones(len(items),bool)
    good[data.ids[logits.argmax(1)!=data.labels]-1]=False
    groups=Counter()
    for j,row in enumerate(items):
        part="prior" if j<prior else ("impact" if DOUBLE in row["facts"] else "other")
        sub=part+"_"+row["kind"]
        groups[sub]+=int(good[j])
    return dict(**stats,correct=groups)


def keep(current,reference):
    old=reference["correct"]
    win=current["correct"]
    return (current["rms_ratio"]<.18 and current["max_ratio"]<.55 and
            all(win[k]>=v for k,v in old.items()) and current["paired"]>=reference["paired"]
            and win["impact_observed"]>old["impact_observed"] and
            win["impact_counterfactual"]>old["impact_counterfactual"])


def rank(stats):
    n=stats["correct"]
    return (n["impact_observed"],n["other_observed"]+n["other_portrait"],
            n["impact_counterfactual"],n["prior_counterfactual"],stats["paired"],-stats["loss"])


def train(args):
    if digest(args.model)!=BASE_HASH:
        raise ValueError("base hash mismatch")
    metadata=json.loads((args.data/"split.json").read_text("utf8"))
    held=load(args.data/"dev.jsonl")
    prior=metadata["dev"]["prior"]
    if not 0<prior<len(held):
        raise ValueError("development boundary")
    raw,valid=[list(captured(args.data/(s+".jsonl"),args.cache/s)) for s in ("train","dev")]
    vocabulary=sorted({int(i) for split in (raw,valid) for _,ids,*_ in split for i in ids})
    table={token:i for i,token in enumerate(vocabulary)}
    seen=sorted({table[int(i)] for _,ids,*_ in raw for i in ids})
    w,eps=projection(args.model,args.lib,vocabulary)
    fit=Data(raw,table,w,eps)
    dev=Data(valid,table,w,eps)
    parts=tasks(raw,table)
    del raw,valid
    basis=[project(w,seen,targets).astype("f") for _,targets,_ in parts]
    ref_a,ref_b=read_params(args.reference)
    a,b=read_params(args.initial)
    original=diagnostics(dev,ref_a,ref_b,held,prior)
    start=diagnostics(dev,a,b,held,prior)
    print("reference",original["correct"],"start",start["correct"],flush=True)
    args.output.mkdir(exist_ok=False,parents=True)
    margins=[2.,4.,7.,10.]
    grids=[]
    best=None
    saved=None
    for scale in args.scale:
        if not 0<scale<=1:
            raise ValueError("invalid scale")
        init=b*np.float32(scale)
        bb=np.concatenate([init,*basis],axis=1)
        for mode in args.mode:
            for strength in args.penalty:
                candidates=[solve(fit,idx,targets,a,init,mode,strength,margins)
                            for _,targets,idx in parts]
                for j,m1 in enumerate(margins):
                    for k,m2 in enumerate(margins):
                        aa=np.concatenate([a,candidates[0][j],candidates[1][k]])
                        stats=diagnostics(dev,aa,bb,held,prior)
                        good=keep(stats,original)
                        entry=dict(scale=scale,mode=mode,ridge=strength,choice=m1,defense=m2,
                                   eligible=good,**stats)
                        grids.append(entry)
                        if good and (not best or rank(stats)>rank(best)):
                            best=entry
                            saved=(aa.copy(),bb.copy())
                top=max(grids[-len(margins)**2:],key=rank)
                print(scale,mode,strength,"observed/controls",
                      top["correct"]["impact_observed"],top["correct"]["impact_counterfactual"],
                      "eligible",sum(r["eligible"] for r in grids),"size",
                      round(top["rms_ratio"],3),round(top["max_ratio"],3),flush=True)
    record=dict(base_sha256=BASE_HASH,reference=digest(args.reference),initial_adapter=digest(args.initial),
                data_sha256=digest(args.data/"split.json"),baseline=original,
                start=start,grid=grids,matrices=["blk.27.ffn_down.weight"],
                targets={name:dict(branches=len(idx),tokens=[vocabulary[i] for i in targets])
                         for name,targets,idx in parts},best=best)
    if saved:
        file=args.output/"duel.gguf"
        export_lora(file,*saved)
        aa,bb=read_params(file)
        if not np.array_equal(aa,saved[0]) or not np.array_equal(bb,saved[1]):
            raise ValueError("adapter round trip failed")
        record.update(adapter_sha256=digest(file),parameters=aa.size+bb.size,rank=aa.shape[0],
                      trained_parameters=(aa.shape[0]-a.shape[0])*aa.shape[1])
        print("selected",best["correct"],best["paired"],record["adapter_sha256"])
    (args.output/"fit.json").write_text(json.dumps(record,indent=2),encoding="utf8")


if __name__=="__main__":
    ap=argparse.ArgumentParser()
    for key in ("lib","model","data","cache","reference","initial","output"):
        ap.add_argument(key,type=Path)
    ap.add_argument("--scale",type=float,nargs="+",default=[1.,.9])
    ap.add_argument("--mode",choices=["replay","protect"],nargs="+",default=["replay"])
    ap.add_argument("--penalty",type=float,nargs="+",default=[.0001,.001,.01])
    train(ap.parse_args())
