"""Recreate the choice to wait for recovery after a style probe.

The new alternative is offered on both sides of the contrast and the
original non-retaliating probe remains legal. Ground follow-ups are counted
only at confirmed, actionable first hits. An interrupted combo is not a stop.
"""
import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path
import random
import re

from corpus import (AFTER_STEP, GROUND, SWITCH, digest,
                    identity, label)
from impact_data import append, held, write
from switch_data import EXCLUDE
from worker import load

RESERVE = EXCLUDE + ("cross07/live", "controls07/switch")
RESPONSES = (SWITCH, AFTER_STEP)


RATE = re.compile(r"续招(?:至少占|不到)三分之二。")


def with_rate(facts):
    match=GROUND.search(facts)
    if not match or len(GROUND.findall(facts)) != 1 or int(match[1]) < 3 or int(match[2]) > int(match[1]):
        raise ValueError("missing or inconsistent continuation evidence")
    phrase="续招至少占三分之二。" if 3*int(match[2])>=2*int(match[1]) else "续招不到三分之二。"
    if RATE.search(facts):
        raise ValueError("rate repeated")
    return facts[:match.end()]+phrase+facts[match.end():]


def replay(row, rate=False):
    if SWITCH not in row["choices"] or AFTER_STEP in row["choices"]:
        return row
    match=GROUND.search(row["facts"])
    if not match or int(match[1]) < 3:
        return row
    choices = list(row["choices"])
    choices.insert(choices.index(SWITCH)+1, AFTER_STEP)
    target = label(row["facts"], choices)
    if not target or (target[1] != row["target"] and
                      (row["target"], target[1]) != (SWITCH, AFTER_STEP)):
        raise ValueError("new branch changed unrelated label")
    facts=with_rate(row["facts"]) if rate else row["facts"]
    return dict(row, facts=facts, choices=choices, target=target[1], focus=target[0], recovery_menu=True)


def contrast(row, rng, test=False):
    """Keep the current exchange and the number of opportunities fixed."""
    if not set(RESPONSES).issubset(row["choices"]) or row["target"] not in RESPONSES:
        return []
    numbers=GROUND.findall(row["facts"])
    if len(numbers)!=1:
        raise ValueError("missing opportunity history")
    opportunities, linked = map(int,numbers[0])
    if not 0 <= linked <= opportunities or opportunities < 3:
        raise ValueError("unusable link record")
    threshold = (2*opportunities+2)//3
    low, high = rng.randrange(threshold), rng.randint(threshold, opportunities)
    if not test:
        low = rng.choice((0,threshold-1,low))
        high = rng.choice((threshold,opportunities,high))
    result=[]
    for mark,follows in enumerate((low,high)):
        changed=GROUND.sub(f"地面命中可接{opportunities}次，实接{follows}次。", row["facts"])
        if RATE.search(changed):
            changed=with_rate(RATE.sub("",changed))
        target=label(changed,row["choices"])
        if not target or target[1]!=RESPONSES[mark]:
            raise ValueError("incorrect recovery contrast")
        result.append(dict(row, facts=changed, kind="return_control", control=mark, target=target[1], focus=target[0]))
    return result


def examples(rows, frozen, seed, test=False):
    counts=Counter()
    for row in rows:
        if row["kind"] not in ("switch_replay","observed") or AFTER_STEP not in row["choices"]:
            continue
        rng=random.Random(f'{seed}/{row["source"]}/{row["move"]}')
        for _ in range(60):
            pair=contrast(row,rng,test)
            if not pair:
                counts["not_due"]+=1
                break
            if not any(identity(p) in frozen for p in pair):
                counts["complete"]+=1
                yield from pair
                break
        else:
            counts["exhausted"]+=1
    print("contrast groups",dict(counts))


def pairs(rows):
    grouped=defaultdict(list)
    for row in rows:
        if row["kind"]!="return_control" or not set(RESPONSES).issubset(row["choices"]):
            raise ValueError("return pair only")
        grouped[row["source"],row["move"]].append(row)
    for key, items in grouped.items():
        items.sort(key=lambda r:r["control"])
        if [r["control"] for r in items]!=[0,1] or [r["target"] for r in items]!=list(RESPONSES):
            raise ValueError(("incorrect pair",key))
        shared=set()
        for r in items:
            m=GROUND.search(r["facts"])
            if (not m or len(GROUND.findall(r["facts"]))!=1 or int(m[1])<3 or int(m[2])>int(m[1])
                    or label(r["facts"], r["choices"]) != (r["focus"], r["target"])):
                raise ValueError(("invalid opportunity history",key))
            facts=r["facts"]
            if RATE.search(facts):
                raw=RATE.sub("",facts)
                if with_rate(raw)!=facts:
                    raise ValueError("false follow-up rate")
                suffix=raw[m.end(2):]
            else:
                suffix=facts[m.end(2):]
            shared.add((r["instruction"],tuple(r["choices"]),bool(RATE.search(facts)),facts[:m.start(2)],suffix))
        if len(shared)!=1:
            raise ValueError(("different prompt or choices",key))
        yield items


def prepare(root, source, output, holdouts, probe=False, rate=False):
    names = ("live",) if probe else ("train","dev")
    meta = json.loads((source/"split.json").read_text("utf8"))
    frozen, _=held(holdouts)
    sets={}
    for name in names:
        path=source/(name+".jsonl")
        if meta[name]["sha256"]!=digest(path):
            raise ValueError("source changed")
        data=[]
        for raw in load(path):
            if probe and replay(raw)!=raw:
                raise ValueError("probes require the actual dual menu")
            if not append(data,replay(raw,rate),frozen):
                raise ValueError("duplicate observation")
        sets[name]=data
    output.mkdir(parents=True,exist_ok=False)
    for j,(name,rows) in enumerate(sets.items()):
        initial=len(rows)
        additions=[]
        for ex in examples(rows,frozen,121791+j+int(probe)*10,probe):
            if not append(additions,ex,frozen):
                raise ValueError("duplicate contrast")
        groups=sum(1 for _ in pairs(additions))
        if not groups:
            raise ValueError("no usable pairs")
        file="return" if probe else name
        if not probe:
            rows.extend(dict(r,id=initial+r["id"]) for r in additions)
        entry={} if probe else meta[name]
        materials=additions if probe else rows
        entry.update(write(materials,output/(file+".jsonl")),source=digest(source/(name+".jsonl")),
                     paired=groups, excluded_inputs=[digest(p) for p in holdouts],
                     reply_counts=Counter(r["target"] for r in materials if r["target"] in RESPONSES))
        print(file,len(materials),dict(entry["reply_counts"]))
        if probe:
            meta={file:entry}
    (output/"split.json").write_text(json.dumps(meta,indent=2,ensure_ascii=False),encoding="utf8")


if __name__=="__main__":
    p=argparse.ArgumentParser()
    for key in ("root","source","output"):
        p.add_argument(key,type=Path)
    p.add_argument("--probes",action="store_true")
    p.add_argument("--rate",action="store_true")
    p.add_argument("--exclude",type=Path,nargs="*",default=[])
    args=p.parse_args()
    holdouts=[args.root/(f+".jsonl") for f in RESERVE]+args.exclude
    prepare(args.root,args.source,args.output,holdouts,args.probes,args.rate)
