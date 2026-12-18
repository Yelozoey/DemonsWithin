"""Summarize complete local fights, keeping model answers separate from motor outcomes."""
import argparse
from collections import Counter
import json
import math
from statistics import median
from pathlib import Path

from battle import audit
from corpus import digest
from pressure_score import episodes, restored, retry_summary, summarize as after_contact
from switch_score import outcomes, total as switches


def read(path):
    return json.loads(path.read_text("utf-8-sig"))


def p95(items):
    return sorted(items)[math.ceil(.95*len(items))-1]


def decision_flow(rows):
    """Partition completed replies by their first use, irrespective of later events.

    Interruption and final verdict can coexist. Keep the unrecovered
    interruption as the displayed reason, as DuelMoveReport.Row.Note does.
    A later replacement of an already used action does not undo its use.
    """
    stages = Counter()
    tactics = {}
    reasons = {"notApplied": Counter(), "appliedOnly": Counter()}
    for row in rows:
        applied, used = row["appliedAt"], row["usedAt"]
        tactic = row["selection"]["tactic"]
        if (not tactic or min(applied, used) < 0 or
                applied and not 0 < row["receivedAt"] <= applied or
                used and (not 0 < applied <= used or row["used"] != tactic)):
            raise ValueError("invalid move handoff")
        stage = "used" if used else "appliedOnly" if applied else "notApplied"
        stages[stage] += 1
        tactics.setdefault(tactic, Counter())[stage] += 1
        if not used:
            reason = row.get("interruption") or row.get("verdict") or "unknown"
            reasons[stage][reason] += 1
    return dict(stages=stages, reasons=reasons, tactics=tactics)


def cases(spec):
    """Each scenario must be played by the same set of real weight files."""
    table={}
    scripts={}
    arms={}
    for pair,arm,source,expected in spec["cases"]:
        key,scenario=pair.split(":")
        if (not key.isalnum() or not arm.isalnum() or not source and expected!="base"
                or source and (len(expected)!=64 or any(c not in "0123456789abcdef" for c in expected))
                or expected!=arms.setdefault(arm,expected) or scenario!=scripts.setdefault(key,scenario)):
            raise ValueError("inconsistent arm or scenario")
        bucket=table.setdefault(arm,{})
        if key in bucket:
            raise ValueError("duplicate bout")
        bucket[key]=expected
    if (len(arms)<2 or len(arms)!=len(set(arms.values()))
            or len(set(scripts.values()))!=len(scripts) or any(set(r)!=set(scripts) for r in table.values())):
        raise ValueError("incomplete or duplicated comparison")
    return table


def group(root,tag,arm,plans,seen):
    matches={}
    times=[]
    moves=[]
    profiles=[]
    pressure=[]
    reactive=[]
    trades=[]
    for key,identity in plans.items():
        name=f"{tag}-{arm}-{key}"
        folder=root/name
        facts=audit(folder,identity)
        source,=(folder/"MoveReports").glob("*.json")
        report=read(source)
        duel=read(folder/"round.json")
        if facts["raw"] in seen or facts["events"] in seen:
            raise ValueError("reused recording")
        if facts["requested"] not in (identity, "") or facts["requests"]!=len(report["moves"]):
            raise ValueError("engine or decision count changed")
        seen.update((facts["raw"],facts["events"]))
        moves.extend(report["moves"])
        profiles.append(report["portrait"])
        times.extend(m["answer"]["elapsedMs"]for m in report["moves"])
        episodes_here=list(episodes(name,report,duel,True))
        retried=list(restored(name,report,duel))
        probes=list(outcomes(name,report["moves"],duel))
        pressure.extend(episodes_here)
        reactive.extend(retried)
        trades.extend(probes)
        facts.update(round=name,flow=decision_flow(report["moves"]),after=after_contact(episodes_here),retry=retry_summary(retried),
                     switches=switches(probes),file=source.name)
        matches[key]=facts
    answers=[m["answer"] for m in moves]
    keys=("requests","valid","inTime","adopted","used","scorable","match","echoOrders","echoHits",
          "dealt","received","defenseProposed","defenseAdopted","defenseHit","linkedDamage","linked",
          "guarded","dodged","startupAttempts","workerRecovery")
    aggregate={key:sum(m[key] for m in matches.values()) for key in keys}
    aggregate.update(p95=p95(times),median=median(times),maximum=max(times),
                     serverP95=p95([a["serverMs"]for a in answers]),
                     waitingP95=p95([a["waitingMs"]for a in answers]),
                     startupMax=max(m["startupMs"] for m in matches.values()),
                     complete=sum(a["complete"] for a in answers),
                     portraits=sum(p["answer"]["complete"] for p in profiles),
                     portraitTargets=sum(bool(r["portraitTarget"]) for r in matches.values()),
                     portraitMatches=sum(bool(r["portraitTarget"]) and r["portrait"]==r["portraitTarget"]
                                         for r in matches.values()),
                     outcomes=Counter(m["outcome"] for m in matches.values()),
                     flow=decision_flow(moves),
                     after=after_contact(pressure),retry=retry_summary(reactive),switches=switches(trades))
    counts = aggregate["flow"]["stages"]
    if (counts["used"] != aggregate["used"] or counts["appliedOnly"] + counts["used"] != aggregate["adopted"] or
            not aggregate["requests"]==aggregate["valid"]==aggregate["complete"] or
            not 0<=aggregate["used"]<=aggregate["adopted"]<=aggregate["valid"] or
            aggregate["portraits"]!=len(plans)):
        raise ValueError("not all model answers arrived")
    return dict(weights=next(iter(plans.values())),summary=aggregate,bouts=matches)


def review(root,tag):
    if not tag.isalnum():
        raise ValueError("invalid comparison name")
    path=root/(tag+"-执行条件.json")
    spec=read(path)
    table=cases(spec)
    seen=set()
    result={arm:group(root,tag,arm,entries,seen) for arm,entries in table.items()}
    return dict(tag=tag,engine=spec["engine"],worker=spec["worker"],spec=digest(path),arms=result)


if __name__=="__main__":
    ap=argparse.ArgumentParser()
    ap.add_argument("root",type=Path,help="folder of verified per-bout reports and round logs")
    ap.add_argument("tag")
    ap.add_argument("output",type=Path)
    args=ap.parse_args()
    record=review(args.root,args.tag)
    with args.output.open("x",encoding="utf8") as f:
        json.dump(record,f,ensure_ascii=False,indent=2)
    for name,result in record["arms"].items():
        a=result["summary"]
        print(name,*[a[k]for k in ("complete","inTime","adopted","used","p95","maximum",
                                 "echoHits","echoOrders","dealt","received","portraitMatches")],
              a["after"]["outcomes"],a["retry"])
