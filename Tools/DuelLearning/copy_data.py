"""Controlled histories for copying an opener versus exploiting its recovery.

A single useful imitation is not a reason to discard that style. A miss
or repeated copies change the preferred answer. The legal menu, timing,
movement, actual player style and cadence are fixed throughout a triplet.
All extra histories are marked synthetic, never live.
"""
import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path
import re

from corpus import COUNTER, COPY, LINK, PERIOD, SWITCH, digest, identity, label
from impact_data import append, held, write
from return_data import RESERVE
from worker import load

CASES = ("我刚模仿一次，最近一次打中了。", "我刚模仿一次，最近一次没打中。",
         "我已连续模仿至少两次，最近一次打中了。")
ANCHOR = re.compile(r"起手重复\d+次。(?:常接同样第二招。)?(?:出手节奏可预测。)?")
LAST = re.compile(r"我(?:刚模仿一次|已连续模仿至少两次)，最近一次(?:没打中|打中了)。")


def alternatives(row):
    text,choices=row["facts"],row["choices"]
    if (row["kind"] not in ("switch_replay","switch_control","observed") or
            not {SWITCH,COUNTER}.issubset(choices) or row["target"] not in (COPY,LINK) or
            "模仿" in text or "上次被骗" in text):
        return []
    m, eligible = ANCHOR.search(text),PERIOD.search(text)
    if not m or not eligible or int(eligible[3])<2 or int(eligible[3])>=int(eligible[2]):
        return []
    if label(text,choices)!=(row["focus"],row["target"]) or len(ANCHOR.findall(text))!=1:
        raise ValueError("unsupported imitation source")
    group=[]
    for i,stamp in enumerate(CASES):
        facts=text[:m.end()]+stamp+text[m.end():]
        goal=label(facts,choices)
        if not goal or goal[1]!=(row["target"] if i==0 else COUNTER):
            raise ValueError("unrelated context changed")
        group.append(dict(row, facts=facts,kind="copy_control",control=i,copy_source=identity(row),
                          focus=goal[0],target=goal[1]))
    return group


def groups(rows):
    items=defaultdict(list)
    for row in rows:
        if row["kind"]!="copy_control":
            raise ValueError("unexpected case")
        items[row["copy_source"]].append(row)
    for key, case in items.items():
        case.sort(key=lambda p:p["control"])
        if [r["control"] for r in case]!=[0,1,2]:
            raise ValueError("partial imitation comparison")
        template=case[0]
        base=LAST.sub("",template["facts"])
        src=dict(template,kind="observed",facts=base)
        if identity(src)!=key or len(ANCHOR.findall(base))!=1 or len(PERIOD.findall(base))!=1:
            raise ValueError("unknown source")
        expected=alternatives(src)
        if len(expected)!=3 or any(a[k]!=b[k] for a,b in zip(expected,case)
                for k in ("source","move","step","instruction","choices","facts","target","focus")):
            raise ValueError("inconsistent comparison")
        yield case


def build(source, destination, excluded, probe=False):
    seen,_=held(excluded)
    source_meta=json.loads((source/"split.json").read_text("utf8"))
    names=("live",) if probe else ("train","dev")
    original={name:load(source/(name+".jsonl"))for name in names}
    for rows in original.values():
        for row in rows:
            if identity(row) in seen:
                raise ValueError("overlapping inputs")
            seen.add(identity(row))
    destination.mkdir(exist_ok=False,parents=True)
    info={} if probe else source_meta
    for name,rows in original.items():
        additions=[]
        skips=0
        for row in rows:
            variants=alternatives(row)
            if not variants:
                continue
            if any(identity(r) in seen for r in variants):
                skips+=1
                continue
            for item in variants:
                if not append(additions,item,seen):
                    raise ValueError("duplicate comparison")
        count=sum(1 for _ in groups(additions))
        if not count:
            raise ValueError("empty comparison for "+name)
        label_key="copy" if probe else name
        if not probe:
            prefix=len(rows)
            rows.extend(dict(r,id=prefix+r["id"])for r in additions)
        output=additions if probe else rows
        meta=info.setdefault(label_key,{})
        meta.update(write(output,destination/(label_key+".jsonl")),
                    comparisons=count,skipped_comparisons=skips,
                    comparison_source=digest(source/(name+".jsonl")),
                    comparison_goals=Counter(r["target"]for r in additions),
                    excluded_inputs=[digest(p) for p in excluded])
        print(name,"rows",len(output),"groups",count,"skipped",skips,meta["comparison_goals"])
    (destination/"split.json").write_text(json.dumps(info,indent=2,ensure_ascii=False),encoding="utf8")


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    for key in ("root","source","output"):
        parser.add_argument(key,type=Path)
    parser.add_argument("--exclude",type=Path,nargs="+",default=[])
    parser.add_argument("--probes",action="store_true")
    args=parser.parse_args()
    reserved=[args.root/(key+".jsonl") for key in RESERVE]+args.exclude
    build(args.source,args.output,reserved,args.probes)
