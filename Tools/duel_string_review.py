"""Review identical attack schedules across movement and recovery branches."""
import argparse
from collections import Counter, defaultdict
import csv
import itertools
import json
from pathlib import Path
from statistics import median


MOTION = ("standard","straight","brief","arc","shallow")
RESPONSES = ("standard","single","straight","ready")
CONDITIONAL = ("straight","ready","read")


def check_return(r):
    strike=int(r["returnStart"])
    reply=int(r["replyAt"])
    setup=int(r["retreatAt"])
    if reply and (not setup or not setup <= reply <= setup+42 or int(r["replySegment"]) not in (1,2,3)):
        raise ValueError("unverified response")
    if strike:
        if "watchAt" in r and (not reply<=int(r["watchAt"])<strike or
                not int(r["replySegment"])<=int(r["watchSegment"])<=3 or
                r["watchResult"] not in ("Guarded","Miss","Dodged")):
            raise ValueError("no verified link to counter")
        if (r["arm"]!="read" or int(r["lead"]) in (0,48)
                or not 0 < setup < reply < strike or r["returnReason"]
                or r["response"] not in ("Guarded","Miss","Dodged")):
            raise ValueError("counter not committed to a visible recovery")
    elif (int(r["returnDamage"]) or r["returnVerdict"]!="None"
          or setup and r["arm"]=="read" and not r["returnReason"]):
        raise ValueError("unverified counter")
    if (not 0<=int(r["returnDamage"])<=int(r["dealt"]) or
            int(r["returnDamage"]) and r["returnVerdict"] not in ("Hit","Guarded")):
        raise ValueError("unverified return damage")


def summarize(rows):
    total = lambda key: sum(int(r[key]) for r in rows)
    return dict(n=len(rows),retreats=sum(int(r["retreatAt"])>0 for r in rows),
                first=Counter(r["firstVerdict"] for r in rows),firstLoss=total("firstLoss"),
                received=total("received"),afterFirst=total("received")-total("firstLoss"),
                dealt=total("dealt"),net=total("dealt")-total("received"),
                withoutLoss=sum(int(r["received"])==0 for r in rows),
                retaliation=sum(int(r["returnAt"])>0 for r in rows),
                third=sum(int(r["segments"])>=3 for r in rows),
                endDistance=round(median(float(r["lastGap"]) for r in rows),3) if rows else None)


def compare(rows, arms, complete=True):
    groups = defaultdict(dict)
    for r in rows:
        form, gap, lead = int(r["form"]),float(r["gap"]),int(r["lead"])
        key = (form,gap,lead)
        arm = r["arm"]
        if arm not in arms or arm in groups[key]:
            raise ValueError("unexpected arm or duplicate")
        if not (0<=int(r["firstLoss"])<=int(r["received"]) and 0<=int(r["dealt"]) and
                0<=int(r["segments"])<=int(r["attackCount"])<=3 and
                int(r["retreatAt"])>=0 and 0<=int(r["frames"])<=30 and 0<=float(r["travel"])<=9):
            raise ValueError("invalid strike or motion data")
        if (arm not in ("standard","single") and
                (bool(int(r["retreatAt"]))!=bool(int(r["frames"])) or
                 bool(int(r["frames"]))!=bool(float(r["travel"])))):
            raise ValueError("unverified probe action")
        if arms==CONDITIONAL:
            check_return(r)
        groups[key][arm]=r
    delays=(4,8,12,16,21,28,36)
    expected=(0,*delays,48) if arms==CONDITIONAL else delays
    if complete and set(groups)!=set(itertools.product(range(4),(.84,1.05,1.42),expected)):
        raise ValueError("grid doesn't match test")
    for key,group in groups.items():
        if set(group)!=set(arms):
            raise ValueError(("partial group",key))
    matched={k:g for k,g in groups.items() if all(int(r["start"])==k[2]+1 for r in g.values())}
    if not matched:
        raise ValueError("no paired cases")
    def pack(entries):
        return {a:summarize([g[a] for _,g in entries]) for a in arms}
    info=dict(conditions=len(groups),matched=len(matched),arms=pack(list(matched.items())))
    for i,x in enumerate(("form","gap","lead")):
        info[x]={str(v):pack([(k,g)for k,g in matched.items() if k[i]==v])
                 for v in sorted({k[i]for k in groups})}
    if arms==CONDITIONAL:
        probes=[g["read"]for g in groups.values()]
        middle=[(k,g)for k,g in matched.items()if k[2] in delays]
        info["common"]=pack(middle)
        info["returns"]=dict(started=sum(bool(int(r["returnStart"])) for r in probes),
                             hits=sum(r["returnVerdict"]=="Hit" for r in probes),
                             damage=sum(int(r["returnDamage"]) for r in probes),
                             reasons=Counter(r["returnReason"]for r in probes if r["returnReason"]),
                             responses=Counter(r["response"]for r in probes),
                             waitedThrough=sum(int(r.get("watchSegment",0))>int(r["replySegment"]) for r in probes),
                             returnedAfterLink=sum(int(r.get("watchSegment",0))>int(r["replySegment"]) and
                                                   int(r["returnStart"])>0 for r in probes),
                             simultaneousOrLate=sum(int(r["lead"]) in (0,48)for r in probes))
    return info


if __name__=="__main__":
    cli=argparse.ArgumentParser()
    cli.add_argument("path",type=Path)
    cli.add_argument("output",type=Path)
    cli.add_argument("--responses",action="store_true")
    cli.add_argument("--conditional",action="store_true")
    args=cli.parse_args()
    with args.path.open(encoding="utf-8-sig") as f:
        result=compare(csv.DictReader(f),CONDITIONAL if args.conditional else RESPONSES if args.responses else MOTION)
    args.output.write_text(json.dumps(result,indent=2),encoding="utf8")
    print("matched",result["matched"])
    if args.conditional: print(result["returns"])
    for name,facts in result["arms"].items():
        print(name, facts["firstLoss"],facts["received"],facts["dealt"],facts["net"],facts["retaliation"])
