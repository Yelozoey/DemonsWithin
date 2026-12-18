"""Compare renewed interruptions and recent contact separately, on the same schedule."""
import argparse
from collections import Counter, defaultdict
import csv
from hashlib import sha256
import json
from pathlib import Path


def validate(row):
    r={k:int(v) if k not in ("gap","result") else v for k,v in row.items()}
    r["gap"]=float(r["gap"])
    if (r["late"] or r["mode"] not in range(4) or not 0<r["open"] or r["segments"] not in range(1,6)
            or not 0<=r["damage"]<=r["dealt"] or r["received"]<0 or r["attempts"]<r["opportunities"]):
        raise ValueError("unexpected late action or invalid state")
    first,final=r["firstLost"],r["lastLost"]
    if (r["opportunities"]>0)!=(first>0 and final>=first):
        raise ValueError("missing physical interruption")
    if r["opportunities"]>=2 and (r["mode"]%2!=1 or first==final):
        raise ValueError("unearned renewal")
    start,source,contact=r["used"],r["source"],r["lastWhenUsed"]
    if start:
        if (r["segments"]<2 or not 0<r["offered"]<=start or not first<=source==final<=contact<=r["lastContact"]
                or not 8<=start-contact<=34 or start-source>210 or source<=0):
            raise ValueError("invalid second chance")
    elif source or contact or r["result"]!="None" or r["damage"]:
        raise ValueError("outcome assigned with no move")
    if r["damage"] and r["result"] not in ("Guarded","Hit"):
        raise ValueError("unverified damage")
    return r


def summarize(rows):
    return dict(count=len(rows),renewed=sum(r["opportunities"]>1 for r in rows),
        used=sum(r["used"]>0 for r in rows),hit=sum(r["result"]=="Hit" for r in rows),
        late=sum(r["late"] for r in rows),direct=sum(r["damage"]for r in rows),
        dealt=sum(r["dealt"]for r in rows),received=sum(r["received"]for r in rows),
        outcomes=Counter(r["result"]for r in rows if r["used"]))


def compare(rows,full=True):
    cells=defaultdict(dict)
    for row in rows:
        r=validate(row)
        case=cells[r["form"],r["gap"],r["forced"]]
        if r["mode"] in case:
            raise ValueError("duplicate variation")
        case[r["mode"]]=r
    if not cells or any(len(cell)!=4 for cell in cells.values()):
        raise ValueError("missing variation")
    grid={(s,d,k) for s in (1,2,3) for d in (.89,1.14,1.50) for k in (-1,0,98,109,116)}
    if full and set(cells)!=grid:
        raise ValueError("unexpected case matrix")
    for case in cells.values():
        if len({(r["open"],r["firstHit"],r["firstLost"]) for r in case.values()})!=1:
            raise ValueError("experiment diverged before first interruption")
    def by_variant(f):
        return {k:summarize([cell[i] for case,cell in cells.items() if f(case)])
                for i,k in enumerate(("old","renew","contact","both"))}
    return dict(total=by_variant(lambda _:True),natural=by_variant(lambda c:c[2]<0),
                first=by_variant(lambda c:c[2]==0),twice=by_variant(lambda c:c[2]>0))


if __name__=="__main__":
    ap=argparse.ArgumentParser()
    ap.add_argument("trace",type=Path)
    ap.add_argument("output",type=Path)
    opts=ap.parse_args()
    with opts.trace.open(encoding="utf-8-sig",newline="") as handle:
        report=compare(csv.DictReader(handle))
    with opts.output.open("x",encoding="utf8") as f:
        json.dump(dict(sha256=sha256(opts.trace.read_bytes()).hexdigest(),scores=report),f,indent=2)
    for name,counts in report.items():
        print(name,[(k,*[m[key]for key in ("renewed","used","hit","direct","dealt","received")])
                    for k,m in counts.items()])
