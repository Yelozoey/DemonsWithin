"""Matched, physical retreat trials. A response has to start on the same tick.

The test records the FIRST attack result, not the outcome of a whole combo.
A reliable pure spacing demonstration cannot use a guard or a dodge.
"""
from collections import Counter, defaultdict
from pathlib import Path
from statistics import median
import argparse
import csv
import itertools
import json
import math


def matches(rows):
    groups = defaultdict(dict)
    for r in rows:
        key = (int(r["form"]), float(r["gap"]), int(r["lead"]))
        arm = r["arm"]
        if arm not in ("normal","forecast") or arm in groups[key]:
            raise ValueError(("duplicate or missing arm",key))
        used = int(r["executed"])
        if (used not in (0,1) or used != int(int(r["first"])>0) or
                r["defense"] not in ("True","False") or int(r["loss"])<0 or
                not all(math.isfinite(float(r[k])) for k in ("gap","travel","projected"))):
            raise ValueError(("bad action evidence",key))
        if arm == "forecast" and ((int(r["frames"])>0)!=bool(used) or
                                  (float(r["projected"])>0)!=bool(used)):
            raise ValueError(("movement did not start",key))
        groups[key][arm] = r
    for key, pair in groups.items():
        if set(pair)!={"normal","forecast"}:
            raise ValueError(("unpaired",key))
        yield key,pair


def metric(rows):
    retreat = [r for r in rows if int(r["executed"])]
    clean = [r for r in rows if r["verdict"]=="Miss" and r["defense"]=="False"]
    return dict(n=len(rows),retreat=len(retreat),early=sum(int(r["first"])<int(r["step"]) for r in retreat),
                healthLost=sum(int(r["loss"]) for r in rows),first=Counter(r["verdict"] for r in rows),
                pureWhiffs=len(clean),withDefense=sum(r["defense"]=="True" for r in rows),
                medianNet=round(median(float(r["travel"]) for r in rows),3) if rows else None,
                medianDurationSteps=median(int(r["frames"]) for r in retreat) if retreat and
                any(int(r["frames"]) for r in retreat) else None)


def report(rows, complete=True):
    data = dict(matches(rows))
    expected = set(itertools.product(range(4),(.76,.9,1.1,1.23,1.55),(3,6,10,16,21,28)))
    if complete and set(data)!=expected:
        raise ValueError("incomplete motion grid")
    common, excluded = [],Counter()
    for (form,gap,lead), pair in data.items():
        a,b=pair["normal"],pair["forecast"]
        if int(a["step"])!=int(b["step"]) or int(a["step"])<1:
            excluded["different_or_missing_start"]+=1
        elif "None" in (a["verdict"],b["verdict"]):
            excluded["unresolved"]+=1
        else:
            common.append(((form,gap,lead),pair))
    def compare(source):
        return {arm:metric([pair[arm] for _,pair in source]) for arm in ("normal","forecast")}
    result=dict(conditions=len(data),common=len(common),excluded=excluded,all=compare(list(data.items())),
                matched=compare(common),near=compare([x for x in common if x[0][1]<1.25]),
                control=compare([x for x in common if x[0][1]>=1.25]))
    for name,i in (("form",0),("gap",1),("lead",2)):
        result[name]={str(v):compare([x for x in common if x[0][i]==v]) for v in sorted(set(k[i] for k in data))}
    return result


if __name__=="__main__":
    cli=argparse.ArgumentParser()
    cli.add_argument("path",type=Path)
    cli.add_argument("output",type=Path)
    x=cli.parse_args()
    with x.path.open(encoding="utf-8-sig") as tape:
        result=report(csv.DictReader(tape))
    x.output.write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding="utf8")
    print(result["common"],result["excluded"],result["near"])
