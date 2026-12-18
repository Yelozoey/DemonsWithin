"""Held-out, matched pressure probes derived only from the new untrained fights."""
import argparse
from collections import Counter
import csv
import json
from pathlib import Path
import random

from corpus import identity, digest, HIGH, LOW, BLOCK, DODGE, label
from pair_loss import STATUS
from worker import load


def expand(inputs, frozen):
    """Each control group keeps exactly the same observed string and allowed menu."""
    rng=random.Random(31609)
    seen=set()
    for row in inputs:
        if row["kind"]!="observed" or not {BLOCK,DODGE}.issubset(row["choices"]):
            continue
        current=STATUS.search(row["facts"])
        if not current:
            continue
        text=row["facts"]
        tail=text[current.end():]
        if not tail.startswith((HIGH,LOW)):
            continue
        end=tail.removeprefix(HIGH) if tail.startswith(HIGH) else tail.removeprefix(LOW)
        key=(text[:current.start()],end,tuple(sorted(row["choices"])))
        if key in seen:
            continue
        seen.add(key)
        # A 20ms tick with a 950ms cooldown yields odd multiples of 10.
        wait=20*rng.randrange(3,47)+10
        low=rng.randrange(25,50)
        high=rng.randrange(50,72)
        critical=rng.randrange(73,97)
        group=[]
        for meter,cooldown in ((low,0),(high,0),(high,wait),(critical,0),(critical,wait)):
            prefix="架势未耗过半" if meter<50 else "架势已耗过半"
            cd=f"闪避冷却还剩{cooldown}毫秒" if cooldown else "闪避冷却已结束"
            status=f"{prefix}，{meter}%。{cd}。" + (HIGH if meter>=72 else LOW)
            facts=key[0]+status+end
            topic,goal=label(facts,row["choices"])
            group.append(dict(row,kind="counterfactual",facts=facts,target=goal,focus=topic))
        hashes={identity(x) for x in group}
        if len(hashes)==len(group) and not hashes.intersection(frozen):
            frozen.update(hashes)
            yield group


def make(live,prior,destination):
    items=load(live)
    excluded={identity(r) for r in items}
    for path in prior:
        excluded.update(identity(r) for r in load(path))
    probes=[]
    for i,group in enumerate(expand(items,excluded),1):
        for row in group:
            probes.append(dict(row,id=len(probes)+1,group=i))
    if not probes:
        raise ValueError("no previously unseen pressure groups")
    destination.mkdir(parents=True,exist_ok=False)
    file=destination/"pressure.jsonl"
    file.write_text("".join(json.dumps(x,ensure_ascii=False)+"\n" for x in probes),encoding="utf8")
    meta=dict(input=digest(live),excluded=[digest(x) for x in prior],groups=len(probes)//5,
              rows=len(probes),sha256=digest(file))
    (destination/"split.json").write_text(json.dumps(dict(pressure=meta),indent=2),encoding="utf8")
    print(meta["groups"],"matched groups;",meta["rows"],"counterfactuals")


def score(split,predictions):
    source=load(split)
    rows={r["id"]:r for r in source}
    for path in predictions:
        meta=json.loads(path.with_suffix(".json").read_text("utf8"))
        if meta["capture"] or meta["split"]!=digest(split) or not meta["shuffled"]:
            raise ValueError("not an evaluation of this split")
        used=set()
        totals=Counter()
        passed=Counter()
        with path.open(encoding="utf-8-sig") as f:
            for r in csv.DictReader(f):
                k=int(r["id"])
                ref=rows[k]
                if k in used or ref["target"]!=r["target"] or r["answer"] not in ref["choices"]:
                    raise ValueError("duplicate sample, invalid label or answer")
                used.add(k)
                i=(k-1)%5
                good=r["answer"]==ref["target"]
                totals[i]+=good
                passed[ref["group"]]+=good
        if used!=rows.keys():
            raise ValueError("incomplete split")
        print(path.stem, "all 5",sum(n==5 for n in passed.values()),"/",len(passed),
              "individual",sum(totals.values()),"/",len(used),"each",*[totals[i] for i in range(5)])


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("source",type=Path)
    parser.add_argument("files",type=Path,nargs="+")
    parser.add_argument("--output",type=Path)
    args=parser.parse_args()
    if args.output:
        make(args.source,args.files,args.output)
    else:
        score(args.source,args.files)

