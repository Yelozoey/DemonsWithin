"""Append new supervised states. Existing branch records must have identical complete rows."""
from pathlib import Path
import argparse
import csv
import json
import shutil
import struct
from corpus import digest
from worker import load, run


def splice(bin_file, out, offset):
    with bin_file.open("rb") as f:
        while buf := f.read(12):
            number, pos, count = struct.unpack("<III",buf)
            if not 2 <= count <= 24:
                raise ValueError("invalid token count")
            size = (count*2 + 8960 + 1536)*4
            row = f.read(size)
            if len(row) != size:
                raise ValueError("truncated feature")
            out.write(struct.pack("<III", number+offset,pos,count))
            out.write(row)


def extend(bin_dir, library, model, original, old_cache, updated, output, split):
    old = load(original/(split+".jsonl"))
    current = load(updated/(split+".jsonl"))
    if old != current[:len(old)]:
        raise ValueError("cache prefix inputs, labels or candidate order changed")
    previous = json.loads((old_cache/(split+".json")).read_text(encoding="utf8"))
    worker = bin_dir/"DuelFeatureCapture.exe"
    base = digest(model)
    prior = digest(old_cache/(split+".bin"))
    if (previous.get("shuffled") or previous.get("adapter") or
            "model" in previous and previous["model"] != base or
            "features" in previous and previous["features"] != prior):
        raise ValueError("wrong base or corrupt features")
    if not previous["capture"] or previous["worker"] != digest(worker) or previous["rows"] != len(old) or (
            previous["split"] != digest(original/(split+".jsonl"))):
        raise ValueError("previous extractor or training split not identical")
    cache = output/("delta-"+split)
    cache.mkdir(parents=True,exist_ok=False)
    batch = cache/(split+".jsonl")
    items = [dict(row, id=i+1) for i,row in enumerate(current[len(old):])]
    batch.write_text("".join(json.dumps(x,ensure_ascii=False)+"\n" for x in items),encoding="utf8")
    (cache/"split.json").write_text(json.dumps({split:dict(sha256=digest(batch))}),encoding="utf8")
    run(argparse.Namespace(dataset=batch,capture=True,adapter=None,output=batch.with_suffix(".csv"),
                           bin=bin_dir,lib=library,model=model,device="gpu",shuffle=False,seed=1216,limit=None))
    result = output/(split+".bin")
    with result.open("xb") as stream:
        splice(old_cache/result.name,stream,0)
        splice(batch.with_suffix(".bin"),stream,len(old))
    checks = dict(previous,split=digest(updated/batch.name),rows=len(current),reused=len(old),model=base,
                  features=digest(result),prior=prior)
    result.with_suffix(".json").write_text(json.dumps(checks,indent=2),encoding="utf8")


if __name__=="__main__":
    ap=argparse.ArgumentParser()
    for key in ("bin","lib","model","original","old","data","out"):
        ap.add_argument(key,type=Path)
    ap.add_argument("--split",choices=["train","dev"])
    x=ap.parse_args()
    for name in ([x.split] if x.split else ["train","dev"]):
        extend(x.bin,x.lib,x.model,x.original,x.old,x.data,x.out,name)

