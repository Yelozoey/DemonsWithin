"""Fit live FFN weights for the two legal endings of a retreat decision."""
import argparse
from collections import Counter
import json
from pathlib import Path

import numpy as np

from corpus import AFTER_STEP, SWITCH, digest
from fit import BASE_HASH, Data, captured, normalize
from fit_impacts import learn_features
from fit_pressure import direction
from fit_switch import branch_weights
from gguf_weights import export_lora, projection, read_params
from return_data import pairs, RESPONSES
from worker import load


def locate(entries):
    count=Counter()
    for r,ids,*_ in entries:
        if r["target"] in RESPONSES and AFTER_STEP in r["choices"] and len(ids)==2:
            count[r["target"],int(ids[0]),int(ids[1])]+=1
    conflicting=[(min(n,count[SWITCH,j,i]),i,j) for (goal,i,j),n in count.items()
                 if goal==AFTER_STEP and count[SWITCH,j,i]]
    if not conflicting:
        raise ValueError("no distinct conclusion branches")
    _,positive,negative=max(conflicting)
    return positive,negative


def margin_rows(entries, positive, negative):
    indices=[]
    other=set()
    for j,(r,ids,*_) in enumerate(entries):
        choices=set(map(int,ids))
        if (r["target"] in RESPONSES and AFTER_STEP in r["choices"] and
                choices=={positive,negative}):
            if (int(ids[0])==positive)!=(r["target"]==AFTER_STEP):
                raise ValueError("inverted counter labels")
            indices.append(j)
        else:
            other.update(choices-{positive,negative})
    if not indices:
        raise ValueError("empty branch")
    return indices,other


def test(data, rows, twins, a, b):
    scores=data.eval(a,b)
    norm,_=normalize(data.z+(data.x@a.T)@b.T,data.eps)
    logits=data.base+(norm-data.base_features)@data.w.T
    bad=set(data.ids[logits.argmax(1)!=data.labels].tolist())
    for group in ("step","return","other","old"):
        def keep(r):
            if group=="old":
                return AFTER_STEP not in r["choices"]
            if group=="other":
                return r["target"] not in RESPONSES and AFTER_STEP in r["choices"]
            return (AFTER_STEP in r["choices"] and r["kind"]=="switch_replay" and
                    r["target"]==(SWITCH if group=="step" else AFTER_STEP))
        sub=[r for r in rows if keep(r)]
        scores[group]=sum(r["id"] not in bad for r in sub)
        scores[group+"_total"]=len(sub)
    scores["twins"]=sum(all(r["id"] not in bad for r in pair) for pair in twins)
    scores["twins_total"]=len(twins)
    return scores


def decide(new, old):
    stable=("old","other","paired","observed","portrait","style_control","reconstructed","counterfactual")
    eligible=bool(new["rms_ratio"]<.18 and new["max_ratio"]<.55 and new["twins"]>old["twins"] and
                  all(new[k]>=old[k] for k in stable))
    rates=[new[k]/new[k+"_total"] for k in ("step","return","twins")]
    return eligible, (min(rates),sum(rates),new["accuracy"],-new["loss"])


def protect_prefix(data, hidden, first, second, count, strength=.001):
    """Keep the old decision active on earlier prefixes only.

    A switch/no-switch coordinate trained on R7 extrapolates on the added
    suffix. Refit this row on training activations to be quiet there while
    preserving its previous response at other observed branches. No runtime
    mask or tag is used, and no held-out input enters this regression.
    """
    if not count:
        return first
    if len(first)!=18 or len(hidden)==0:
        raise ValueError("expected a switch adapter and measured suffixes")
    hidden=np.asarray(hidden,dtype=int)
    candidates=np.setdiff1d(np.arange(len(data.x)),hidden)
    anchors=np.random.default_rng(121710).choice(candidates,size=count,replace=False)
    indices=np.concatenate([hidden,anchors])
    h=data.x[indices].astype(np.float64)
    h/=np.maximum(1e-8,np.linalg.norm(data.z[indices],axis=1,keepdims=True))
    active=h@first[-1].astype(np.float64)
    goal=np.zeros_like(active)
    goal[:len(hidden)]=-active[:len(hidden)]
    correction=learn_features(h,goal[:,None],strength)
    row=first.copy()
    row[-1]+=correction[0].astype("f")
    if not np.isfinite(row).all():
        raise ValueError("nonfinite prefix update")
    return row


def fit(args):
    if digest(args.model)!=BASE_HASH:
        raise ValueError("different base model")
    first,second=read_params(args.initial)
    train,dev=(list(captured(args.data/(name+".jsonl"),args.cache/name)) for name in ("train","dev"))
    tok=sorted({int(i) for d in (train,dev) for _,ids,*_ in d for i in ids})
    key={n:j for j,n in enumerate(tok)}
    w,eps=projection(args.model,args.lib,tok)
    fitset,held=(Data(d,key,w,eps) for d in (train,dev))
    y,n=locate(train)
    ix,other=margin_rows(train,y,n)
    rows=load(args.data/"dev.jsonl")
    twins=list(pairs(r for r in rows if r["kind"]=="return_control"))
    baseline=test(held,rows,twins,first,second)
    first=protect_prefix(fitset,ix,first,second,args.prefix_anchors)
    head=(w[key[y]]-w[key[n]]).astype(np.float64)
    vector=direction(head,w[[key[i] for i in sorted(other)]])
    inputs=fitset.x[ix]
    state=fitset.z[ix]+(inputs@first.T)@second.T
    norm,scale=normalize(state,eps)
    prior=norm@head
    sign=np.where(fitset.labels[ix]==key[y],1.,-1.)
    ratios=branch_weights([fitset.rows[j] for j in ix])
    xx=inputs.astype(np.float64)*scale
    margins=[1.,2.,4.,6.,9.]
    want=sign[:,None]*margins-prior[:,None]
    hinge=sign[:,None]*np.maximum(0.,np.asarray(margins)-(sign*prior)[:,None])
    target=np.column_stack((hinge,want))*ratios[:,None]
    xx*=ratios[:,None]
    if args.anchors:
        pool=np.flatnonzero(fitset.base[:,key[y]] < -1e7)
        picked=np.random.default_rng(217).choice(pool,size=args.anchors,replace=False)
        sample=fitset.x[picked]
        _,norms=normalize(fitset.z[picked]+(sample@first.T)@second.T,eps)
        xx=np.vstack((xx,sample.astype(np.float64)*norms*.25))
        target=np.pad(target,[(0,len(picked)),(0,0)])
    adjusted=test(held,rows,twins,first,second)
    if any(not baseline[k+"_total"] for k in ("step","return","twins")):
        raise ValueError("insufficient validation coverage")
    trials=[]
    best=selected=None
    for penalty in (.00001,.0001,.001,.01,.1,1.):
        updates=learn_features(xx,target,penalty)
        for i,update in enumerate(updates):
            a=np.vstack((first,update.astype("f")))
            b=np.column_stack((second,vector.astype("f")))
            result=test(held,rows,twins,a,b)
            eligible,rank=decide(result,baseline)
            trial=dict(ridge=penalty,margin=margins[i%len(margins)],symmetric=i>=len(margins),
                       eligible=eligible,**result)
            trials.append(trial)
            if eligible and (best is None or rank>best):
                best=rank
                selected=a,b,trial
    args.output.mkdir(parents=True,exist_ok=False)
    result=dict(initial_adapter=digest(args.initial),base_sha256=BASE_HASH,anchors=args.anchors,
                data_sha256=digest(args.data/"split.json"),trained_parameters=xx.shape[1]*(1+int(args.prefix_anchors>0)),
                prefix_anchors=args.prefix_anchors,adjusted=adjusted,
                tokens=[y,n],rows=len(ix),protected=len(other),positive=int((sign>0).sum()),
                baseline=baseline, grid=trials)
    if selected:
        a,b,selection=selected
        p=args.output/"duel.gguf"
        export_lora(p,a,b)
        result.update(parameters=a.size+b.size,adapter_sha256=digest(p),best=selection)
    (args.output/"fit.json").write_text(json.dumps(result,indent=2),encoding="utf8")
    print("branches",len(ix),"baseline",baseline,"selected",result.get("best"))


if __name__=="__main__":
    ap=argparse.ArgumentParser()
    for k in ("lib","model","data","cache","initial","output"):
        ap.add_argument(k,type=Path)
    ap.add_argument("--anchors",type=int,default=512)
    ap.add_argument("--prefix-anchors",type=int,default=0)
    fit(ap.parse_args())
