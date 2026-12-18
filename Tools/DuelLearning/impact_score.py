"""Measure free decoding on identical inputs with or without a reference adapter.

Guard, escape and a learned reply must all be available in a six-way test.
Both the selected answer and the entire group's result are reported.
"""
from collections import Counter, defaultdict
import argparse
import json
import math
from pathlib import Path
from statistics import median

from compare import comparison
from corpus import BLOCK, DODGE, DOUBLE, EXPOSED, PROTECTED, digest, label
from impact_data import PATTERN


def p95(values):
    return sorted(values)[math.ceil(.95*len(values))-1]


def split_groups(rows):
    groups=defaultdict(list)
    for r in rows:
        if r["kind"]!="counterfactual" or "control" not in r:
            raise ValueError("only matched controls are allowed")
        groups[r["source"],r["move"]].append(r)
    for key,items in groups.items():
        group=sorted(items,key=lambda x:x["control"])
        if [r["control"] for r in group]!=list(range(6)):
            raise ValueError(("partial control group",key))
        if len({(r["instruction"],tuple(r["choices"]),PATTERN.sub("",r["facts"])) for r in group})!=1:
            raise ValueError(("context or menu changed",key))
        states=[]
        for r,expected in zip(group,(*EXPOSED[:3],PROTECTED[0],EXPOSED[0],EXPOSED[0])):
            m=PATTERN.search(r["facts"])
            if not m or m[1]!=expected or len(PATTERN.findall(r["facts"]))!=1:
                raise ValueError(("prior contacts changed",key))
            states.append(m[0].replace(expected,""))
            if label(r["facts"],r["choices"])!=(r["focus"],r["target"]):
                raise ValueError(("mislabelled control",key))
        if (len(set(states[:4]))!=1 or not all("闪避冷却已结束" in s for s in states[:5]) or
                "闪避冷却还剩" not in states[5] or states[4].split("闪避")[0]!=states[5].split("闪避")[0] or
                [r["target"] for r in group] != [BLOCK,BLOCK,BLOCK,group[3]["target"],DODGE,BLOCK] or
                group[3]["target"] in (BLOCK,DODGE)):
            raise ValueError(("not a controlled comparison",key))
        yield group


def metric(rows,key):
    field="before" if key=="base" else "after"
    def good(r):
        return r[key]==r["target"]
    def tally(items):
        values=[r[field] for r in items]
        return dict(rows=len(items),correct=sum(map(good,items)),p50=round(median(values),2),
                    p95=round(p95(values),2),maximum=max(values))
    result=dict(total=tally(rows))
    kinds={k:[r for r in rows if r["kind"]==k] for k in sorted({r["kind"] for r in rows})}
    for name,data in kinds.items():
        result[name]=tally(data)
    hit=[r for r in rows if DOUBLE in r["facts"]]
    if hit:
        result["impact"]=tally(hit)
        result["actions"]=Counter(r[key] for r in hit)
        for goal in ("cover","escape","cooldown","answer"):
            part=[r for r in hit if (r["focus"]==goal if goal!="answer" else r["target"] not in (BLOCK,DODGE))]
            if part:
                result[goal]=tally(part)
    return result


def summarize(rows,probes=False):
    if not rows:
        raise ValueError("empty experiment")
    summary={k:metric(rows,k) for k in ("base","candidate")}
    if probes:
        groups=list(split_groups(rows))
        for k in summary:
            def solved(group,indices):
                return all(group[i][k]==group[i]["target"] for i in indices)
            summary[k].update(groups=len(groups),correct_groups=sum(solved(g,range(6)) for g in groups),
                              history=sum(solved(g,range(4)) for g in groups),
                              posture=sum(solved(g,(0,4)) for g in groups),
                              cooldown_switch=sum(solved(g,(4,5)) for g in groups),
                              by_control=[sum(solved(g,[j]) for g in groups) for j in range(6)])
    return summary


if __name__=="__main__":
    ap=argparse.ArgumentParser()
    for name in ("dataset","before","after","adapter","output"):
        ap.add_argument(name,type=Path)
    ap.add_argument("--reference",type=Path)
    ap.add_argument("--probes",action="store_true")
    a=ap.parse_args()
    rows=comparison(a.dataset,a.before,a.after,a.adapter,a.reference)
    score=summarize(rows,a.probes)
    score.update(reference=digest(a.reference) if a.reference else "base",adapter=digest(a.adapter),
                 dataset=digest(a.dataset),logs=[digest(a.before),digest(a.after)])
    with a.output.open("x",encoding="utf8") as f:
        json.dump(score,f,indent=2,ensure_ascii=False)
    for k in ("base","candidate"):
        counts=score[k]
        print(k,counts["total"],counts.get("impact"),counts.get("by_control"),counts.get("correct_groups"))
