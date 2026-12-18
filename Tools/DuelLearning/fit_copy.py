"""Fit the decision to keep copying after success or change after failure.

The first token of the ordinary counter competes with opener and pair
imitation. Fit only that direction from real FFN states. The action menu,
response grammar, non-counter token projections and model remain the same.
"""
import argparse
from collections import Counter
import json
from pathlib import Path

import numpy as np

from copy_data import groups
from corpus import COUNTER, COPY, LINK, SWITCH, digest
from fit import BASE_HASH, Data, captured, normalize
from fit_impacts import learn_features, project
from fit_switch import branch_weights
from gguf_weights import export_lora, projection, read_params
from worker import load


def action_token(entries):
    positive=set()
    rival=set()
    for r,ids,*_ in entries:
        if r["kind"]=="copy_control":
            (positive if r["target"]==COUNTER else rival).add(int(ids[0]))
    if len(positive)!=1 or len(rival)<1 or positive&rival:
        raise ValueError("expected an independent ordinary counter branch")
    return next(iter(positive))


def copy_targets(data, token, a, b, anchors):
    indexes, others=[], []
    for j,r in enumerate(data.rows):
        if data.base[j,token]>-1e7:
            if COUNTER in r["choices"] and SWITCH in r["choices"] and r["target"] in (COPY,LINK,COUNTER):
                if (data.labels[j]==token)!=(r["target"]==COUNTER):
                    raise ValueError("mixed label projections")
                indexes.append(j)
            else:
                others.append(j)
    if not indexes or not others:
        raise ValueError("missing comparisons or earlier examples")
    if anchors:
        idx=np.random.default_rng(121711).choice(others,min(len(others),anchors),replace=False)
    else:
        idx=[]
    ix=np.asarray(indexes+list(idx),dtype=int)
    features=data.x[ix]
    z=data.z[ix]+(features@a.T)@b.T
    layer,scale=normalize(z,data.eps)
    scores=data.base[ix]+(layer-data.base_features[ix])@data.w.T
    target=data.labels[ix]
    # Penalize the counter relative to the warranted action, even if a
    # different action currently wins this observation.
    rest=scores.copy()
    rest[:,token]=-1e8
    prior=scores[:,token]-np.where(target==token,rest.max(1),scores[np.arange(len(ix)),target])
    sign=np.where(target==token,1.,-1.)
    rows=[data.rows[j]for j in indexes]
    weights=branch_weights(rows)
    weights=np.concatenate([weights,np.full(len(idx),.42)])
    terms=np.asarray([.5,1.,2.,3.,5.,7.],dtype=np.float64)
    margin=sign[:,None]*np.maximum(0.,terms-(sign*prior)[:,None])
    y=np.column_stack((margin,sign[:,None]*terms-prior[:,None]))
    y[len(indexes):]=0.
    x=features.astype(np.float64)*scale
    counts=Counter(r["target"] for r in rows)
    return x*weights[:,None],y*weights[:,None],terms,dict(labels=counts,anchors=len(idx))


def evaluate(data,rows,controls,a,b):
    stats=data.eval(a,b)
    layer,_=normalize(data.z+(data.x@a.T)@b.T,data.eps)
    scores=data.base+(layer-data.base_features)@data.w.T
    bad=set(data.ids[scores.argmax(1)!=data.labels].tolist())
    stats["triples"]=sum(all(r["id"]not in bad for r in g)for g in controls)
    stats["triples_total"]=len(controls)
    stats["by_history"]=[sum(g[k]["id"]not in bad for g in controls)for k in range(3)]
    real=[r for r in rows if r["kind"]in ("observed","switch_replay") and r["target"] in (COPY,LINK,COUNTER)]
    for code,labels in (("mimic",(COPY,LINK)),("adjust",(COUNTER,))):
        sub=[r for r in real if r["target"]in labels]
        stats[code]=sum(r["id"]not in bad for r in sub)
        stats[code+"_total"]=len(sub)
    return stats


def accepts(candidate,old):
    protect=("paired","portrait","style_control","observed","counterfactual","reconstructed",
             "return_control","switch_control","switch_replay","mimic","adjust")
    if (not candidate["rms_ratio"]<.18 or not candidate["max_ratio"]<.55 or
            any(candidate[k]<old[k] for k in protect)):
        return False
    return (candidate["triples"]>old["triples"] and
            all(x>=y for x,y in zip(candidate["by_history"],old["by_history"])))


def fit(args):
    if digest(args.model)!=BASE_HASH:
        raise ValueError("base does not match")
    train,dev=[list(captured(args.data/(name+".jsonl"),args.cache/name))for name in ("train","dev")]
    vocab=sorted({int(t) for d in (train,dev) for _,ids,*_ in d for t in ids})
    lookup={v:i for i,v in enumerate(vocab)}
    head,eps=projection(args.model,args.lib,vocab)
    seen=sorted({lookup[int(t)] for _,ids,*_ in train for t in ids})
    tok=action_token(train)
    token=lookup[tok]
    vector=project(head,seen,[token]).astype("f")
    learned,held=(Data(samples,lookup,head,eps) for samples in (train,dev))
    a,b=read_params(args.initial)
    x,y,terms,info=copy_targets(learned,token,a,b,args.anchors)
    rows=load(args.data/"dev.jsonl")
    controls=list(groups(r for r in rows if r["kind"]=="copy_control"))
    if not controls:
        raise ValueError("no held-out triplets")
    base=evaluate(held,rows,controls,a,b)
    trials=[]
    winner=best=None
    for penalty in (.00001,.0001,.001,.01,.1,1.):
        for j,delta in enumerate(learn_features(x,y,penalty)):
            aa=np.vstack((a,delta.astype("f")))
            bb=np.column_stack((b,vector))
            stats=evaluate(held,rows,controls,aa,bb)
            test=dict(ridge=penalty,margin=float(terms[j%len(terms)]),symmetric=j>=len(terms),
                      eligible=bool(accepts(stats,base)),**stats)
            trials.append(test)
            rank=(test["triples"],min(test["by_history"]),test["accuracy"],-test["loss"],-test["rms_ratio"])
            if test["eligible"] and (best is None or rank>best):
                best=rank
                winner=aa,bb,test
    args.output.mkdir(exist_ok=False,parents=True)
    meta=dict(base_sha256=BASE_HASH,initial_adapter=digest(args.initial),data_sha256=digest(args.data/"split.json"),
              trained_parameters=x.shape[1],token=tok,protected=len(seen)-1,baseline=base,grid=trials,**info)
    if winner:
        aa,bb,test=winner
        file=args.output/"duel.gguf"
        export_lora(file,aa,bb)
        meta.update(parameters=aa.size+bb.size,best=test,adapter_sha256=digest(file))
    (args.output/"fit.json").write_text(json.dumps(meta,indent=2,ensure_ascii=False),encoding="utf8")
    print("labels",info,"baseline",base["triples"],base["by_history"],"winner",meta.get("best"))


if __name__=="__main__":
    p=argparse.ArgumentParser()
    for k in ("lib","model","data","cache","initial","output"):
        p.add_argument(k,type=Path)
    p.add_argument("--anchors",type=int,default=640)
    fit(p.parse_args())
