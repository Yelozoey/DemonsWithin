"""Fit two FFN directions for defense and choice of guard versus sidestep.

The first direction competes with reads such as imitating or probing. A
different model state, after the shared 'pressure' prefix, picks the response.
All choices are decoded through the existing constrained model during play.
"""
import argparse
import json
from pathlib import Path
import numpy as np

from corpus import BLOCK, DODGE, DOUBLE, SWITCH, digest
from fit import BASE_HASH, Data, captured, normalize
from fit_impacts import learn_features, project
from fit_pressure import task_tokens
from gguf_weights import export_lora, projection, read_params
from risk_data import groups
from worker import load


def tasks(raw):
    dodge,guard=task_tokens(raw)
    first=set()
    for row,ids,*_ in raw:
        if (row["kind"]=="risk_control" and row["target"] in (BLOCK,DODGE)
                and set(map(int,ids))!={dodge,guard}):
            first.add(int(ids[0]))
    if len(first)!=1 or first.intersection((dodge,guard)):
        raise ValueError("ambiguous defense branch")
    return next(iter(first)),dodge,guard


def examples(raw,values,a,b,inputs,anchors):
    main,dodge,guard=inputs
    result=[]
    for name,token in (("choice",main),("response",dodge)):
        samples,previous=[],[]
        for j,(row,ids,*_) in enumerate(raw):
            if values.base[j,token]<-1e7:
                continue
            if SWITCH not in row["choices"]:
                previous.append(j)
                continue
            target=row["target"]
            if ((target in (BLOCK,DODGE) if token==main else target==DODGE)
                    != (values.labels[j]==token)):
                raise ValueError("target does not match a defense token")
            if token==dodge and (values.base[j,guard]<-1e7 or len(ids)!=2):
                raise ValueError("expected guard versus evade")
            samples.append(j)
        if not samples or not previous:
            raise ValueError("incomplete defense data")
        anchor=np.random.default_rng(121712).choice(previous,min(anchors,len(previous)),replace=False)
        sel=np.array(samples+list(anchor),dtype=int)
        feat=values.x[sel]
        state=values.z[sel]+(feat@a.T)@b.T
        normalized,scale=normalize(state,values.eps)
        scores=values.base[sel]+(normalized-values.base_features[sel])@values.w.T
        labels=values.labels[sel]
        positive=labels==token
        original=scores[:,token].copy()
        scores[:,token]=-1e8
        other=np.where(positive,scores.max(1),scores[np.arange(len(sel)),labels])
        prior=original-other
        sign=np.where(positive,1.,-1.)
        strength=np.array([1.25 if values.rows[j]["kind"]=="risk_control" else 1. for j in sel])
        strength[len(samples):]=.45
        levels=np.array([.75,1.5,3.,4.5,6.,9.])
        delta=sign[:,None]*np.maximum(0.,levels-(sign*prior)[:,None])
        y=np.column_stack((delta,sign[:,None]*levels-prior[:,None]))
        y[len(samples):]=0.
        x=feat.astype(np.float64)*scale
        info=dict(train=len(samples),anchors=len(anchor),positive=int(positive[:len(samples)].sum()))
        result.append((x*strength[:,None],y*strength[:,None],levels,info))
    return result


def evaluate(model,cases,a,b):
    stats=model.eval(a,b)
    norm,_=normalize(model.z+(model.x@a.T)@b.T,model.eps)
    scores=model.base+(norm-model.base_features)@model.w.T
    bad=set(model.ids[scores.argmax(1)!=model.labels])
    passed=[all(row["id"] not in bad for row in group) for group in cases]
    stats.update(quads=sum(passed),total=len(passed),
                 double=sum(t for t,g in zip(passed,cases) if DOUBLE in g[0]["facts"]),
                 ordinary=sum(t for t,g in zip(passed,cases) if DOUBLE not in g[0]["facts"]),
                 by_condition=[sum(g[i]["id"] not in bad for g in cases) for i in range(4)])
    return stats


def keep(now,prior):
    keys=("observed","reconstructed","style_control","counterfactual","switch_control","switch_replay",
          "copy_control","return_control","portrait","paired","double","ordinary")
    return (now["rms_ratio"]<.18 and now["max_ratio"]<.55 and now["quads"]>prior["quads"]
            and all(now[k]>=prior[k] for k in keys)
            and all(a>=b for a,b in zip(now["by_condition"],prior["by_condition"])))


def train(args):
    if digest(args.model)!=BASE_HASH:
        raise ValueError("mismatched base model")
    train,dev=[list(captured(args.data/(k+".jsonl"),args.cache/k)) for k in ("train","dev")]
    vocab=sorted({int(tok)for fold in (train,dev)for _,ids,*_ in fold for tok in ids})
    lookup={t:i for i,t in enumerate(vocab)}
    head,eps=projection(args.model,args.lib,vocab)
    tokens=tasks(train)
    targets=[lookup[t]for t in tokens]
    seen=sorted({lookup[int(t)]for _,ids,*_ in train for t in ids})
    vec=project(head,seen,targets)
    directions=np.column_stack((vec[:,0],.5*(vec[:,1]-vec[:,2]))).astype("f")
    learned,held=(Data(fold,lookup,head,eps) for fold in (train,dev))
    a,b=read_params(args.initial)
    jobs=examples(train,learned,a,b,targets,args.anchors)
    cases=list(groups(r for r in load(args.data/"dev.jsonl") if r["kind"]=="risk_control"))
    if not cases:
        raise ValueError("empty validation")
    before=evaluate(held,cases,a,b)
    grids=[]
    winner=best=None
    for penalty in (.00001,.0001,.001,.01,.1,1.):
        fits=[learn_features(x,y,penalty).astype("f") for x,y,*_ in jobs]
        for j,pair in enumerate(zip(*fits)):
            aa=np.vstack((a,*pair))
            bb=np.column_stack((b,directions))
            stats=evaluate(held,cases,aa,bb)
            levels=jobs[0][2]
            picked=dict(ridge=penalty,margin=float(levels[j%len(levels)]),symmetric=j>=len(levels),
                        eligible=bool(keep(stats,before)),**stats)
            grids.append(picked)
            rank=(stats["quads"],min(stats["by_condition"]),stats["accuracy"],-stats["loss"],-stats["rms_ratio"])
            if picked["eligible"] and (winner is None or rank>best):
                best=rank
                winner=aa,bb,picked
    args.output.mkdir(exist_ok=False,parents=True)
    meta=dict(base_sha256=BASE_HASH,initial_adapter=digest(args.initial),data_sha256=digest(args.data/"split.json"),
              trained_parameters=a.shape[1]*2,token=tokens,protected=len(seen)-3,
              baseline=before,grid=grids,labels=[job[-1]for job in jobs])
    if winner:
        aa,bb,best=winner
        path=args.output/"duel.gguf"
        export_lora(path,aa,bb)
        meta.update(parameters=aa.size+bb.size,best=best,adapter_sha256=digest(path))
    (args.output/"fit.json").write_text(json.dumps(meta,indent=2),encoding="utf8")
    print("tasks",meta["labels"],"before",before["quads"],before["by_condition"],"best",meta.get("best"))


if __name__=="__main__":
    p=argparse.ArgumentParser()
    for key in ("lib","model","data","cache","initial","output"):
        p.add_argument(key,type=Path)
    p.add_argument("--anchors",type=int,default=640)
    train(p.parse_args())
