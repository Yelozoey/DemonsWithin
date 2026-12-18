"""Select a checkpoint using the development partition only. Never change the base."""
import argparse
import json
from pathlib import Path
import numpy as np

from corpus import digest
from fit import BASE_HASH, Data, captured, projection
from gguf_weights import read_params, export_lora


def blend(first,second,t):
    """Weighted sum of weight deltas, retaining the exact two factorizations."""
    if not 0<t<1:
        raise ValueError("blend outside open interval")
    a,b=first
    c,d=second
    return np.concatenate((a,c),axis=0),np.concatenate(((1-t)*b,t*d),axis=1)


def acceptable(dev):
    return (all(dev[key]==1.0 for key in ("observed","portrait","reconstructed"))
            and dev["paired"]>128/144 and dev["style_control"]>34/48
            and dev["counterfactual"]>=576/589 and dev["rms_ratio"]<.18 and dev["max_ratio"]<.55)


def quality(dev):
    return .85*dev["score"]+.15*dev["paired"]+.05*(dev["style_control"]-1)


def main(lib,model,data,cache,output,candidates,mix):
    if digest(model)!=BASE_HASH:
        raise ValueError("base model changed")
    rows=list(captured(data/"dev.jsonl",cache/"dev"))
    ids=sorted({int(k) for item in rows for k in item[1]})
    w,eps=projection(model,lib,ids)
    dev=Data(rows,{k:i for i,k in enumerate(ids)},w,eps)
    counts={key:int(mask.sum()) for key,mask in dev.mask.items()}
    if counts!={"observed":273,"portrait":6,"reconstructed":143,"style_control":48,"counterfactual":589} or len(dev.pairs)!=144:
        raise ValueError("requires fixed development groups")
    variants={}
    hashes={}
    for folder in candidates:
        key=folder.name
        p=folder/"duel.gguf"
        meta=json.loads((folder/"fit.json").read_text("utf8"))
        if digest(p)!=meta["adapter_sha256"] or meta["base_sha256"]!=BASE_HASH or key in variants:
            raise ValueError("invalid checkpoint")
        hashes[key]=digest(p)
        variants[key]=read_params(p)
    if mix:
        anchor, *others=list(variants)
        for key in others:
            for t in [.25,.5,.75]:
                variants[f"{anchor}+{key}@{t}"]=blend(variants[anchor],variants[key],t)
    scores={}
    best=None
    for name,weights in variants.items():
        info=dev.eval(*weights)
        valid=acceptable(info)
        score=quality(info)
        scores[name]=dict(info,selection=score,eligible=valid)
        print(name, *(round(count*info[key]) for key,count in counts.items()),
              round(info["paired"]*144),round(score,5),valid,flush=True)
        if valid and (not best or score > scores[best]["selection"]):
            best=name
    output.mkdir(parents=True,exist_ok=False)
    meta=dict(base_sha256=BASE_HASH,manifest=digest(data/"split.json"),models=hashes,counts=counts,
              scores=scores,selected=best)
    if best:
        a,b=variants[best]
        export_lora(output/"duel.gguf",a,b)
        meta.update(adapter_sha256=digest(output/"duel.gguf"),parameters=a.size+b.size)
    (output/"selection.json").write_text(json.dumps(meta,indent=2),encoding="utf8")
    print("selected",best)


if __name__=="__main__":
    ap=argparse.ArgumentParser()
    for key in ("lib","model","data","cache","out"):
        ap.add_argument(key,type=Path)
    ap.add_argument("folders",nargs="+",type=Path)
    ap.add_argument("--mix",action="store_true",help="also compare quarter blends relative to the first adapter")
    args=ap.parse_args()
    main(args.lib,args.model,args.data,args.cache,args.out,args.folders,args.mix)

