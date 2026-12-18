"""Compare a second chance to decide with the prior mirror in paired Unity runs."""
import argparse
from collections import Counter, defaultdict
import csv
import json
from pathlib import Path

ARMS = ("spent","retry")
PLANS = ("one","short","long","hold","back","late","none")
COUNTERS = dict(pull="move",slide="dodge",side="dodge",block="guard",
                extend="continued", **{"break":"continued"})


def validate(r):
    a = r["arm"]
    plan = r["plan"]
    if a not in ARMS or (plan not in PLANS and plan not in COUNTERS) or int(r["late"]):
        raise ValueError("unexpected arm, plan or late attack")
    if plan in COUNTERS and (not 0 < int(r["requested"]) <= int(r["departed"]) or
                             r["exitKind"] != COUNTERS[plan]):
        raise ValueError("unconfirmed player action")
    first, hit, contact, offer, strike = [int(r[k]) for k in ("first","interrupted","contact","offer","restore")]
    total, out, loss, received = [int(r[k]) for k in ("dealt","damage","loss","received")]
    if not (0 <= out <= total and 0 <= loss <= received):
        raise ValueError("unknown damage")
    if plan == "none" and (any(int(r[k]) for k in ("first","opener","launched","after","interrupted"))
                           or received or total):
        raise ValueError("attack without a player opening")
    if offer:
        if (a != "retry" or not 0 < first <= hit <= contact < offer or plan in ("one","none")
                or int(r["segments"]) < 2 or not 8 <= offer-contact <= 34 or offer-hit > 210
                or r["pose"] not in ("Ready","Recovery") or not 0 < float(r["offerGap"]) <= 1.95):
            raise ValueError("unearned chance")
    elif contact or r["pose"] or float(r["offerGap"]):
        raise ValueError("missing opportunity")
    if strike:
        if not (0 < offer <= strike and int(r["version"]) > 0 and r["outcome"] in
                ("None","Hit","Guarded","Miss","Dodged")):
            raise ValueError("unverified return")
    elif out or r["outcome"]!="None" or int(r["version"]) != -1:
        raise ValueError("damage without a started attack")
    if out and r["outcome"] not in ("Hit","Guarded"):
        raise ValueError("damage without a contact")


def summary(rows):
    total = lambda k: sum(int(r[k]) for r in rows)
    made = lambda k: sum(int(r[k]) > 0 for r in rows)
    return dict(n=len(rows),stopped=made("interrupted"),eligible=made("offer"),started=made("restore"),
                hits=sum(r["outcome"]=="Hit" for r in rows),direct=total("damage"),answered=made("after"),
                dealt=total("dealt"),received=total("received"),net=total("dealt")-total("received"),
                verdict=Counter(r["outcome"] for r in rows if int(r["restore"])))


def compare(rows, complete=True):
    cells=defaultdict(dict)
    for r in rows:
        validate(r)
        key=(int(r["form"]), float(r["gap"]), r["plan"], int(r["lead"]))
        if r["arm"] in cells[key]:
            raise ValueError("repeated case")
        cells[key][r["arm"]]=r
    exits=any(k[2] in COUNTERS for k in cells)
    plans=tuple(COUNTERS) if exits else PLANS
    gaps=(.82,1.08,1.39) if exits else (.88,1.14,1.46)
    grid={(s,g,p,t) for s in range(4) for g in gaps for p in plans
          for t in ((-1,8) if exits else (-1,) if p=="none" else (-1,6,10))}
    if not cells or complete and set(cells)!=grid:
        raise ValueError("incomplete test grid")
    for key,group in cells.items():
        if set(group)!=set(ARMS):
            raise ValueError("missing comparison")
        a,b = (group[k] for k in ARMS)
        if any(a[k] != b[k] for k in ("first","loss","opener","launched","interrupted")):
            raise ValueError(("different initial exchange",key))
        if not int(b["offer"]) and any(a[k]!=b[k] for k in ("dealt","received","after","segments")):
            raise ValueError(("changed without visible opening",key))
    def arms(items):
        return {a:summary([g[a] for g in items]) for a in ARMS}
    paths = {p:arms([g for k,g in cells.items() if k[2]==p]) for p in plans}
    return dict(matched=len(cells),arms=arms(list(cells.values())),byPlan=paths,
                natural=arms([g for k,g in cells.items() if k[3]==-1 and k[2]!="none"]),
                injected=arms([g for k,g in cells.items() if k[3]>=0]),
                withOpportunity=arms([g for g in cells.values() if int(g["retry"]["offer"])]))


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("table",type=Path)
    parser.add_argument("result",type=Path)
    args=parser.parse_args()
    with args.table.open(encoding="utf-8-sig") as f:
        scores=compare(csv.DictReader(f))
    with args.result.open("x",encoding="utf8") as f:
        json.dump(scores,f,indent=2)
    print("matched",scores["matched"])
    for m in ("arms","natural","injected","withOpportunity"):
        print(m,scores[m]["retry"])
