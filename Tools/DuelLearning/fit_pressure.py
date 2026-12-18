"""Fit a rank-one continuation of the Qwen final FFN for competing action logits.

Every example is a real teacher-forced model activation. The new trainable
row predicts a signed correction to the current margin. Project the output
direction away from unrelated training alternatives. RMSNorm is a positive
scalar, so the sign of a logit difference equals the sign of the dot product
before dividing by the new RMS. Only training targets enter the ridge fit.
There is no auxiliary classifier or logit rewriting at inference.
"""
import argparse
from collections import Counter
import json
from pathlib import Path
import numpy as np

from corpus import digest
from fit import BASE_HASH, Data, captured, normalize
from gguf_weights import export_lora, projection, read_params


def task_tokens(entries):
    # Locate an actual two-way disagreement shared by both classes.
    counts=Counter()
    for row,ids,*_ in entries:
        if row["focus"] in ("escape","cover","cooldown") and len(ids)==2:
            counts[(row["focus"]=="escape",*map(int,ids))]+=1
    candidates=[(min(count,counts[(False,j,i)]),i,j)
                for (escape,i,j),count in counts.items() if escape and counts[(False,j,i)]]
    if not candidates:
        raise ValueError("no opposing action pair")
    _,a,b=max(candidates)
    return a,b


def direction(head,protected):
    """Low-norm solution with unit response to the selected two-token margin."""
    vec=np.asarray(head,dtype=np.float64)
    if len(protected):
        columns=np.asarray(protected,dtype=np.float64).T
        vec=vec-columns@np.linalg.lstsq(columns,vec,rcond=1e-8)[0]
    gain=vec@head
    if gain<=1e-10:
        raise ValueError("cannot separate decision from protected vocabulary")
    return vec/gain


def ridge(features,targets,strength):
    """Solve the dual form for fewer decisions than trainable coordinates."""
    if strength<=0 or not np.isfinite(strength):
        raise ValueError("ridge penalty must be positive")
    gram=features@features.T
    gram.flat[::len(gram)+1]+=strength*np.trace(gram)/len(gram)
    return (np.linalg.solve(gram,targets).T@features)


def accepted(candidate,original):
    tasks=("observed","reconstructed","portrait","style_control","counterfactual","paired")
    return (candidate["rms_ratio"]<.18 and candidate["max_ratio"]<.55
            and all(candidate[key]>=original[key] for key in tasks)
            and candidate["paired"]>original["paired"])


def run(args):
    if digest(args.model)!=BASE_HASH:
        raise ValueError("base model mismatch")
    a,b=read_params(args.initial)
    raw,dev=[list(captured(args.data/(k+".jsonl"),args.cache/k)) for k in ("train","dev")]
    vocab=sorted({int(i) for split in (raw,dev) for _,ids,*_ in split for i in ids})
    lookup={token:k for k,token in enumerate(vocab)}
    w,eps=projection(args.model,args.lib,vocab)
    fit=Data(raw,lookup,w,eps)
    held=Data(dev,lookup,w,eps)
    positive,negative=task_tokens(raw)
    other=set()
    pairs=[]
    for j,(row,ids,*_) in enumerate(raw):
        if set(map(int,ids))=={positive,negative} and row["focus"] in ("escape","cover","cooldown"):
            if (int(ids[0])==positive)!=(row["focus"]=="escape"):
                raise ValueError("inconsistent pressure labels")
            pairs.append(j)
        else:
            other.update(int(i) for i in ids if int(i) not in (positive,negative))
    head=(w[lookup[positive]]-w[lookup[negative]]).astype(np.float64)
    vec=direction(head,w[[lookup[t] for t in sorted(other)]])
    state=fit.z[pairs]+(fit.x[pairs]@a.T)@b.T
    normalized,scale=normalize(state,eps)
    x=fit.x[pairs].astype(np.float64)*scale
    prior=normalized@head
    y=np.where(fit.labels[pairs]==lookup[positive],1.,-1.)
    # Encourage reliable margins without punishing already correct large ones.
    margins=np.asarray([2.,4.,6.,8.])
    correction=y[:,None]*np.maximum(0.,margins[None,:]-y[:,None]*prior[:,None])
    old=held.eval(a,b)
    trials=[]
    winner=None
    score=None
    for penalty in (.001,.01,.1,1.,10.):
        updates=ridge(x,correction,penalty)
        for margin,row in zip(margins,updates):
            aa=np.concatenate([a,row[None,:].astype("f")])
            bb=np.concatenate([b,vec[:,None].astype("f")],axis=1)
            stats=held.eval(aa,bb)
            valid=accepted(stats,old)
            info=dict(margin=float(margin),ridge=penalty,eligible=bool(valid),**stats)
            trials.append(info)
            rank=(stats["paired"],stats["counterfactual"],stats["style_control"],-stats["loss"])
            if valid and (score is None or rank>score):
                score=rank
                winner=(aa,bb,info)
    args.output.mkdir(parents=True,exist_ok=False)
    metadata=dict(base_sha256=BASE_HASH,initial_adapter=digest(args.initial),
                  data_sha256=digest(args.data/"split.json"), rows=len(pairs),
                  tokens=[positive,negative],protected=len(other),
                  baseline=old,grid=trials,trained_parameters=fit.x.shape[1])
    if winner:
        aa,bb,info=winner
        file=args.output/"duel.gguf"
        export_lora(file,aa,bb)
        metadata.update(adapter_sha256=digest(file),best=info,parameters=aa.size+bb.size)
    (args.output/"fit.json").write_text(json.dumps(metadata,indent=2),encoding="utf8")
    print("decisions",len(pairs),"baseline pairs",old["paired"],"best",metadata.get("best"))


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    for key in ("lib","model","data","cache","initial","output"):
        parser.add_argument(key,type=Path)
    run(parser.parse_args())

