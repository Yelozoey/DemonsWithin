"""Paired second exchanges in Unity. Compare with and without an observed whiff."""
import argparse
from collections import Counter, defaultdict
import csv
from hashlib import sha256
import json
from pathlib import Path

PLANS=("pull","pause","stay","change","side","expired")


def validate(row):
    r={k:int(v) if k not in ("plan","result","gap") else v for k,v in row.items()}
    r["gap"]=float(r["gap"])
    if (r["memory"] not in (0,1) or r["episode"] not in (1,2) or r["plan"] not in PLANS
            or r["open"]!=r["start"]+1 or r["start"]<0 or min(r["dealt"],r["received"],r["damage"])<0):
        raise ValueError("invalid episode")
    first=r["open"]
    stopped,contact,offer,started,held=(r[k] for k in ("broken","contact","offer","taken","withheld"))
    if r["damage"]>r["dealt"] or r["damage"]>0 and r["result"] not in ("Guarded","Hit"):
        raise ValueError("unverified damage")
    if not started and (r["result"]!="None" or r["damage"]) or started and not 0<offer<=started:
        raise ValueError("unverified start")
    for instant in (offer,started,held):
        if instant and not (first<=stopped<=contact<instant and 8<=instant-contact<=34):
            raise ValueError("unearned second chance")
    if held and (not r["memory"] or r["episode"]!=2 or not first<r["departed"]<held
                 or r["plan"] in ("expired","stay","change") or started and started<=held):
        raise ValueError("unexpected retreat response")
    if r["learned"]>r["start"] and (not first<r["departed"]<started<r["learned"] or r["result"]!="Miss"):
        raise ValueError("retreat memory without a miss")
    return r


def tally(rows):
    return dict(count=len(rows),corrected=sum(bool(x["withheld"]) for x in rows),
                started=sum(bool(x["taken"]) for x in rows),dealt=sum(x["dealt"]for x in rows),
                received=sum(x["received"]for x in rows),
                strikes=Counter(x["result"]for x in rows if x["taken"]))


def compare(rows,full=True,other=False):
    grid=defaultdict(dict)
    for raw in rows:
        r=validate(raw)
        group=grid[r["gap"],r["lead"],r["plan"]]
        key=r["episode"],r["memory"]
        if key in group:
            raise ValueError("duplicate exchange")
        group[key]=r
    if not grid:
        raise ValueError("no scored groups")
    gaps,leads=((.91,1.18,1.42,1.60),(6,10)) if other else ((.82,.97,1.28,1.51),(7,9))
    if full and set(grid)!={(d,n,p) for d in gaps for n in leads for p in PLANS}:
        raise ValueError("incomplete experiment")
    pairs=[]
    for key,group in grid.items():
        if len(group)!=4:
            raise ValueError("missing experiment arm")
        a,b=group[1,0],group[1,1]
        earlier,later=group[2,0],group[2,1]
        if (a["start"]!=0 or not a["learned"] or a["learned"]>=earlier["start"]
                or dict(a,memory=1)!=b or earlier["start"]!=later["start"]
                or not earlier["start"] or earlier["learned"] in range(1,earlier["start"]+1)
                or not later["learned"] or later["learned"]<later["open"] and later["learned"]!=a["learned"]
                or earlier["broken"]!=later["broken"] or earlier["contact"]!=later["contact"]
                or earlier["departed"]!=later["departed"]):
            raise ValueError("non-identical setup or stale observation")
        if key[-1]=="expired" and (later["open"]-a["learned"])*.02<=12:
            raise ValueError("not expired")
        if later["withheld"] and (later["withheld"]-a["learned"])*.02>12:
            raise ValueError("late retreat read")
        pairs.append((earlier,later))
    summary={}
    for name in ("all",*PLANS):
        sub=[p for p in pairs if name=="all" or p[0]["plan"]==name]
        if sub:
            summary[name]=dict(control=tally([p[0]for p in sub]),learned=tally([p[1]for p in sub]))
    return summary


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("trace",type=Path)
    parser.add_argument("output",type=Path)
    parser.add_argument("--other",action="store_true")
    args=parser.parse_args()
    with args.trace.open(encoding="utf-8-sig",newline="") as f:
        report=compare(csv.DictReader(f),other=args.other)
    with args.output.open("x",encoding="utf8") as f:
        json.dump(dict(sha256=sha256(args.trace.read_bytes()).hexdigest(),scores=report),f,indent=2)
    print(report["all"])
    for name in PLANS:
        print(name,*[dict(x["strikes"]) for x in report[name].values()])
