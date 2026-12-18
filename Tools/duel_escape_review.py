"""Audit the editor motor sweep. Report late starts separately from common timings."""
import argparse
import csv
from itertools import product
import json
import math
from pathlib import Path
from statistics import median

MODES = dict(stand="",hold="Guard",step="Avoid",fight="FightAvoid",long="Dodge",angled="Dodge",back="Dodge")


def analyze(rows):
    cells={}
    for row in rows:
        key=(int(row["form"]),round(float(row["gap"]),2),int(row["delay"]),int(row["side"]))
        name=row["intent"]
        group=cells.setdefault(key,{})
        if name in group or name not in MODES or row["actual"]!=MODES[name]:
            raise ValueError(("duplicate or wrong motion",key,name))
        count=int(row["events"])
        if (not 1<=count<=2 or (count==2)!=(int(row["t2"])>int(row["t1"])) or
                (count==1)!=(row["result2"]=="None") or int(row["t1"])<0):
            raise ValueError(("inconsistent contacts",key,name))
        if (int(row["started"])<key[2] if name!="stand" else int(row["started"])!=-1):
            raise ValueError(("preempted reaction",key,name))
        if any(not math.isfinite(float(row[m])) or float(row[m])<0 for m in
               ("loss","travel","endGap","posture")):
            raise ValueError("invalid movement or damage")
        group[name]=row
    expected=set(product((2,3),(.95,1.15,1.40,1.75,2.10),(8,10,12,14,16),(-1,1)))
    if cells.keys()!=expected or any(g.keys()!=MODES.keys() for g in cells.values()):
        raise ValueError("incomplete sweep")
    common=[g for key,g in cells.items() if all(int(g[k]["started"])==key[2] for k in MODES if k!="stand")]
    if not common:
        raise ValueError("no shared timing")
    def summary(selection):
        mid=lambda col:median(float(r[col]) for r in selection)
        return dict(n=len(selection),on_time=sum(r["started"]==r["delay"] for r in selection),
                    no_direct_hit=sum("Hit" not in (r["result1"],r["result2"]) for r in selection),
                    second_hit_after_step=sum(r["result1"]=="Dodged" and r["result2"]=="Hit" for r in selection),
                    total_lost=sum(int(r["loss"]) for r in selection),
                    travel=mid("travel"),range=mid("endGap"),far=sum(float(r["endGap"])>2.4 for r in selection),
                    free_after_start=mid("ready") if all(int(r["ready"])>=0 for r in selection) else None)
    return {key:{m:summary([g[m] for g in group]) for m in MODES} for key,group in
            (("all",list(cells.values())),("matched",common))}


if __name__=="__main__":
    cli=argparse.ArgumentParser()
    cli.add_argument("source",type=Path)
    cli.add_argument("report",type=Path)
    a=cli.parse_args()
    with a.source.open(encoding="utf-8-sig") as f:
        result=analyze(csv.DictReader(f))
    a.report.write_text(json.dumps(result,indent=2),encoding="utf8")
    for key,v in result["matched"].items():
        print(key,v["n"],v["no_direct_hit"],v["total_lost"],v["range"],v["free_after_start"])
