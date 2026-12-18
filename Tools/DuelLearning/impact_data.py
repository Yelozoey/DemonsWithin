"""Append observed two-contact decisions and matched comparisons to a frozen corpus.

Round membership is specified before fitting. One source per bout. The independent
probe variant derives six same-menu contexts per eligible input from held-out
observations. Identical instructions + facts never land on both sides of a split.
"""
import argparse
from collections import Counter
import json
from pathlib import Path
import random
import re

from corpus import (BLOCK, DODGE, DOUBLE, EXPOSED, PROTECTED, DANGER, digest,
                    examples, identity, label)
from worker import load

TRAIN = ("bt03-r5-rapid", "bt03-r5-fade", "bt03-r5-far", "bt03-r5-line")
DEV = ("bt03-r5-vary", "bt03-r5-mix")
RESERVED = ("data01/test", "cross01/live", "cross03/live", "cross04/live", "cross05/live",
            "controls04/pressure", "controls05/pressure", "history05/history")
PATTERN = re.compile(re.escape(DOUBLE) + "(" + "|".join(map(re.escape, EXPOSED+PROTECTED)) +
                     r")架势(?:已|未)耗过半，[0-9]+%。闪避冷却(?:已结束|还剩[0-9]+毫秒)。(?:架势接近破防。)?")


def status(spent, cooldown):
    if not (0 <= spent <= 100 and cooldown >= 0):
        raise ValueError("invalid meter")
    meter = "架势已耗过半" if spent >= 50 else "架势未耗过半"
    time = f"闪避冷却还剩{cooldown}毫秒" if cooldown else "闪避冷却已结束"
    return f"{meter}，{spent}%。{time}。" + (DANGER if spent >= 72 else "")


def variants(row, rng, probe=False):
    """Reuse actual menus. Vary only the previous two contacts and public self state."""
    if row["kind"]!="observed" or DOUBLE not in row["facts"]:
        return
    if not {BLOCK,DODGE}.issubset(row["choices"]) or len(PATTERN.findall(row["facts"]))!=1:
        raise ValueError(("unexpected double-contact context",row["source"],row["move"]))
    low, medium, danger = rng.randint(2,49), rng.randint(50,71), rng.randint(73,99)
    cooldown = rng.randint(1,46)*20+10
    # The first four probes keep the posture meter and the cooldown identical.
    changes = [(EXPOSED[0],low,0), (EXPOSED[1],low,0), (EXPOSED[2],low,0),
               (PROTECTED[0],low,0), (EXPOSED[0],danger,0), (EXPOSED[0],danger,cooldown)]
    if not probe:
        changes.extend([(EXPOSED[3],low,0),(PROTECTED[1],low,0),(EXPOSED[0],medium,0),
                        (PROTECTED[0],medium,0), (PROTECTED[0],danger,0),
                        (PROTECTED[0],danger,cooldown), (rng.choice(EXPOSED),medium,cooldown),
                        (rng.choice(PROTECTED),medium,cooldown)])
    for index,(prior,meter,delay) in enumerate(changes):
        changed = PATTERN.sub(DOUBLE+prior+status(meter,delay),row["facts"])
        expected = label(changed,row["choices"])
        if expected:
            yield dict(row,kind="counterfactual",facts=changed,target=expected[1],focus=expected[0],
                       control=index)


def write(rows,path):
    if not rows or any(row["id"]!=j or row["target"] not in row["choices"] or
                       len(set(row["choices"]))!=len(row["choices"]) for j,row in enumerate(rows,1)):
        raise ValueError("invalid row ids or choices")
    with path.open("x",encoding="utf8") as stream:
        for row in rows:
            stream.write(json.dumps(row,ensure_ascii=False)+"\n")
    return dict(rows=len(rows),sha256=digest(path))


def held(paths):
    forbidden,sources=set(),set()
    for path in paths:
        rows=load(path)
        files=json.loads(path.with_name("split.json").read_text("utf8"))[path.stem].get("files",{})
        forbidden.update(map(identity,rows))
        sources.update(files)
        sources.update(files.values())
        sources.update(r["source"] for r in rows)
    return forbidden,sources


def append(rows,raw,frozen):
    if identity(raw) in frozen:
        return False
    frozen.add(identity(raw))
    rows.append(dict(raw,id=len(rows)+1))
    return True


def make(root,previous,output,holdouts,train=TRAIN,dev=DEV,contrasts=None):
    metadata=json.loads((previous/"split.json").read_text("utf8"))
    frozen,earlier=held(holdouts)
    groups={}
    original={}
    for name in ("train","dev"):
        path=previous/(name+".jsonl")
        groups[name]=load(path)
        original[name]=len(groups[name])
        files=metadata[name]["files"]
        earlier.update(files)
        earlier.update(files.values())
        for row in groups[name]:
            if identity(row) in frozen:
                raise ValueError("prior inputs overlap "+name)
            frozen.add(identity(row))
    # Give the observed turns of both sets priority over hypothetical turns.
    staged={}
    for name,sources in [("train",train),("dev",dev)]:
        observed=[]
        for tag in sources:
            file,=(root/tag/"match"/"MoveReports").glob("*.json")
            checksum=digest(file)
            if tag in earlier or checksum in earlier:
                raise ValueError("duplicate or reserved bout "+tag)
            earlier.update([tag,checksum])
            metadata[name]["files"][tag]=checksum
            report=json.loads(file.read_text("utf-8-sig"))
            if not (report["complete"]==report["valid"]==len(report["moves"]) and
                    report["portrait"]["answer"]["complete"]):
                raise ValueError("incomplete source")
            for row in examples(tag,report,report["instruction"]):
                if (row["kind"] in ("observed","portrait") and
                        append(groups[name],row,frozen)):
                    observed.append(row)
        staged[name]=observed
        if not any(DOUBLE in r["facts"] for r in observed):
            raise ValueError("split missing repeated double contacts: "+name)
    for j,(name,rows) in enumerate(groups.items()):
        rng=random.Random(121710+j)
        for row in staged[name]:
            for alt in variants(row,rng):
                append(rows,alt,frozen)
        if contrasts:
            for alt in contrasts(staged[name],frozen,121720+j):
                if not append(rows,alt,frozen):
                    raise ValueError("overlapping change controls")
    output.mkdir(parents=True,exist_ok=False)
    for name,rows in groups.items():
        delta=rows[original[name]:]
        counts=Counter(r["kind"] for r in delta)
        repeated=Counter(r["focus"] for r in delta if DOUBLE in r["facts"] and r["kind"]=="observed")
        metadata[name].update(write(rows,output/(name+".jsonl")),prior=original[name],added=counts,
                              impact_observed=repeated,excluded_inputs=[digest(p) for p in holdouts])
        print(name,len(rows),dict(counts),dict(repeated))
    (output/"split.json").write_text(json.dumps(metadata,indent=2),encoding="utf8")


def probes(path,output,holdouts,seed=172026):
    frozen,_=held([path,*holdouts])
    rows=[]
    skipped=0
    for row in load(path):
        batch=None
        if row["kind"]!="observed" or DOUBLE not in row["facts"]:
            continue
        rng=random.Random(f'{seed}/{row["source"]}/{row["move"]}')
        for _ in range(30):
            options=list(variants(row,rng,True))
            ids=set(map(identity,options))
            if len(ids)==6 and len(set(r["target"] for r in options))==3 and not ids&frozen:
                batch=options
                break
        if not batch:
            skipped+=1
            continue
        for alt in batch:
            if not append(rows,alt,frozen):
                raise ValueError("control overlaps another sample")
    output.mkdir(parents=True,exist_ok=False)
    info=write(rows,output/"impact.jsonl")
    info.update(seed=seed,source=digest(path),excluded_inputs=[digest(p) for p in holdouts],
                groups=len(rows)//6,skipped=skipped)
    (output/"split.json").write_text(json.dumps({"impact":info},indent=2),encoding="utf8")
    print("paired groups",len(rows)//6,"excluded",skipped)


if __name__=="__main__":
    ap=argparse.ArgumentParser()
    ap.add_argument("root",type=Path,help="folder of round directories; weightlab holds prior splits")
    ap.add_argument("previous",type=Path,help="existing dataset folder or held-out .jsonl for probes")
    ap.add_argument("output",type=Path)
    ap.add_argument("--probes",action="store_true")
    ap.add_argument("--exclude",nargs="+",type=Path,default=[])
    args=ap.parse_args()
    excluded=[args.root/"weightlab"/(p+".jsonl") for p in RESERVED]+args.exclude
    if args.probes:
        probes(args.previous,args.output,excluded)
    else:
        make(args.root,args.previous,args.output,excluded)
