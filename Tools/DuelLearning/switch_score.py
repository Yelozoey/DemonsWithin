"""Separate the language model's choices from actionable forecasts and outcomes."""
import argparse
from collections import Counter, defaultdict
import csv
import json
import math
from pathlib import Path

from battle import audit
from compare import comparison
from corpus import AFTER_STEP, BLOCK, DODGE, PERIOD, SWITCH, digest, label
from return_data import RESPONSES, pairs as return_pairs
from copy_data import groups as copy_groups
from risk_data import groups as risk_groups
from impact_score import summarize
from switch_data import pairs


def score(rows, controlled=False):
    result = summarize(rows)
    options = [r for r in rows if SWITCH in r["choices"]]
    if not options:
        raise ValueError("no switch decision")
    dual=controlled and all(r["kind"]=="return_control" for r in options)
    copying=controlled and all(r["kind"]=="copy_control" for r in options)
    risk=controlled and all(r["kind"]=="risk_control" for r in options)
    grouped=risk_groups if risk else copy_groups if copying else return_pairs if dual else pairs
    groups = list(grouped(options)) if controlled else []
    if controlled and len(options) != len(rows):
        raise ValueError("mixed controls")
    for key, metrics in result.items():
        for name, part in (("forecast", [r for r in options if r["target"] in RESPONSES]),
                           ("plain", [r for r in options if r["target"]==SWITCH]),
                           ("return", [r for r in options if r["target"]==AFTER_STEP]),
                           ("danger", [r for r in options if r["target"] in (BLOCK, DODGE)]),
                           ("early", [r for r in options if r["target"] not in (BLOCK,DODGE,*RESPONSES)])):
            metrics[name] = dict(rows=len(part), correct=sum(r[key]==r["target"] for r in part),
                                 chosen=sum(r[key] in RESPONSES for r in part),
                                 counter=sum(r[key]==AFTER_STEP for r in part))
        if groups:
            metrics.update(groups=len(groups),
                           by_history=[sum(g[i][key]==g[i]["target"] for g in groups) for i in range(len(groups[0]))],
                           correct_groups=sum(all(r[key]==r["target"] for r in g) for g in groups))
    return result


def verify_response(name, owner, rows, duel, closed, following):
    """A continuation counts as an attack but not as a style change."""
    first = closed["evidence"]
    start,reply = owner["usedAt"],owner.get("baitReplyStep")
    if len(first)!=2 or first[0]!=start:
        raise ValueError(("invalid probe evidence",name,owner["id"]))
    if reply is None:
        if first[1] and (not following or first[1]!=following["step"]):
            raise ValueError(("reply outside forecast",name,owner["id"]))
        return
    seen = [r for r in rows if r.get("player") and r.get("attack") and start <= r["step"] <= closed["step"]]
    stage = next((e for e in duel["playerStarts"] if start <= e["step"] <= closed["step"] and
                  e["form"] in ("Fist","Snap Kick","Spin Kick","Sweep Kick")), None)
    if first[1]!=reply or reply and (not stage or reply!=stage["step"] or
            stage["segment"]!=owner["baitReplySegment"] or
            (reply-start)*duel["fixedStepSeconds"]>.85001 or
            not any(r["step"]==reply and r["segment"]==stage["segment"] for r in seen)):
        raise ValueError(("reply is not the first visible ground attack",name,owner["id"]))
    if not reply and stage and (stage["step"]-start)*duel["fixedStepSeconds"]<=.85001:
        raise ValueError(("response incorrectly absent",name,owner["id"]))
    if not reply and closed["reason"] not in ("no_response","superseded","interrupted"):
        raise ValueError(("contact without a new swing",name,owner["id"]))
    if reply and "strikes" in duel:
        end=next((x["step"] for x in duel["playerStarts"] if x["step"]>reply),float("inf"))
        strikes=[s for s in duel["strikes"] if s["attacker"]=="Player" and reply<=s["step"]<end
                 and s["clip"]==stage["clip"]]
        if (len(strikes)!=owner["baitReplyContacts"] or sum(s["lost"] for s in strikes)!=owner["baitReplyLoss"]
                or (strikes[-1]["result"] if strikes else "")!=(owner["baitReplyLast"] or "")
                or strikes and (closed["step"]!=strikes[0]["step"] or closed["reason"]!=strikes[0]["result"])):
            raise ValueError(("wrong attribution for the first reply",name,owner["id"]))
    if not reply and any(owner.get(k) for k in ("baitReplySegment","baitReplyContacts","baitReplyLast","baitReplyLoss")):
        raise ValueError(("contact without response",name,owner["id"]))


def verify_defenses(rows,duel):
    """Separate the measured retreat, the defense and the actual counter."""
    accepted=[e for e in duel["llm"] if e["kind"]=="style_cover"]
    decisions=[r for r in rows if r.get("protectedProbe")]
    if (len(accepted)!=len(decisions) or
            sum(r.get("baitDefenses",0) for r in rows)!=len(decisions)):
        raise ValueError("missing defensive handoff")
    by_owner=Counter()
    for r in decisions:
        i=r["protectedProbe"]
        if not 0<i<r["id"]<=len(rows) or rows[i-1]["id"]!=i:
            raise ValueError("unknown protected retreat")
        p=rows[i-1]
        step=r["usedAt"]
        timing=(step-r["step"])*duel["fixedStepSeconds"]
        move=r["used"]
        events=[e for e in accepted if e["requestId"]==i and e["step"]==step and e["tactic"]==move
                and e["evidence"]==[r["id"],r["step"],r["actorVersion"]]]
        asked=[e for e in duel["llm"] if e["kind"]=="style_cover_pending" and e["requestId"]==i
               and e["evidence"]==[r["id"],r["step"],r["actorVersion"]] and e["step"]<=step]
        bodies=[b for b in duel["opponentBehaviors"] if b["step"]==step and b["planId"]==r["id"] and
                b["source"]=="LLM" and b["move"] in (("guard",) if move=="cover_string" else ("avoid","dodge"))]
        if (len(asked)!=1 or len(events)!=1 or len(bodies)!=1 or move not in ("cover_string","leave_string") or
                p["selection"]["reply"]!=AFTER_STEP or p["used"]!="bait_step" or not p["baitSteps"] or
                not 0<p["usedAt"]<p["baitReplyStep"]<=r["step"]<step or
                not r["player"] or not r["attack"] or r["selection"]["tactic"]!=move or
                not 0<r["receivedAt"]<=r["appliedAt"]<=step or r["defenseSeen"]!=step or
                r["defenseVersion"]!=r["actorVersion"] or
                not 155<=r["defenseDelayMs"]<=timing*1000+.51 or
                0<r["firstImpact"]<step or 0<p["baitCounterAt"]<=step):
            raise ValueError("defensive response not confirmed")
        if r["step"]!=p["baitReplyStep"] and not any(
                e["kind"]=="style_wait_link" and e["requestId"]==i and e["step"]==r["step"]
                and e["evidence"][1:]==[r["actorVersion"],r["segment"]] for e in duel["llm"]):
            raise ValueError("unconfirmed follow-up")
        by_owner[i]+=1
    if any(r.get("baitDefenses") and r["baitDefenses"]!=by_owner[r["id"]] for r in rows):
        raise ValueError("counts attributed to the wrong plan")


def counter(name, owner, rows, duel, closed):
    """Measure direct attack damage, not all later damage from this exchange."""
    i, started = owner["id"], owner.get("baitCounterAt",0)
    events=[e for e in duel["llm"] if e["kind"]=="style_return" and e["requestId"]==i]
    attacks=[r for r in rows if r.get("originPlan")==i and r.get("attack") and not r.get("parentPlan")]
    if not started:
        if events or attacks or owner.get("baitCounterVersion"):
            raise ValueError(("unexpected counter",name,i))
        return {}
    first=owner["baitReplyStep"]
    reply=owner.get("baitWatchStep",first)
    if "baitWatchStep" in owner:
        # The first movement and each confirmed continuation must be visible
        # in BOTH the chronological action list and the original plan trace.
        chain=[s for s in duel["playerStarts"] if first<=s["step"]<started]
        events_after=[e for e in duel["llm"] if e["kind"]=="style_wait_link" and e["requestId"]==i]
        if (not chain or chain[0]["step"]!=first or chain[-1]["step"]!=reply or
                chain[0]["segment"]!=owner["baitReplySegment"] or chain[-1]["segment"]!=owner["baitWatchSegment"] or
                owner["baitWatchVersion"]!=owner["baitCounterVersion"] or len(events_after)+1!=len(chain) or
                owner["baitWatchResult"] not in ("Guarded","Dodged","Miss")):
            raise ValueError(("missing continuation",name,i))
        for j,link in enumerate(chain):
            now=link["step"]
            end=chain[j+1]["step"] if j+1<len(chain) else started
            gesture=[r for r in rows if r.get("player") and r.get("attack") and r["step"]==now]
            if (link["segment"]!=chain[0]["segment"]+j or link["form"]!=chain[0]["form"] or
                    len(gesture)!=1 or gesture[0]["segment"]!=link["segment"] or gesture[0]["asset"]!=link["clip"]):
                raise ValueError(("unrelated follow-up",name,i))
            if j:
                e=events_after[j-1]
                if e["step"]!=now or e["evidence"]!=[chain[j-1]["step"],gesture[0]["actorVersion"],link["segment"]]:
                    raise ValueError(("unverified continuation evidence",name,i))
            contacts=[s["result"] for s in duel["strikes"] if s["attacker"]=="Player"
                      and now<=s["step"]<end and s["clip"]==link["clip"]]
            if (not contacts or "Hit" in contacts or contacts[-1] not in ("Miss","Guarded","Dodged") or
                    j+1==len(chain) and contacts[-1]!=owner["baitWatchResult"]):
                raise ValueError(("unsafe or unconfirmed continuation",name,i))
    version=owner["baitCounterVersion"]
    signals=[s for s in duel["opponentBehaviors"] if s["step"]==started and s.get("planId")==i
             and s.get("actionAsset") and s.get("branchState")!="selected"]
    if not (owner["selection"]["reply"]==AFTER_STEP and owner["selection"].get("follow")=="punish_recovery"
            and owner["baitSteps"]>0 and 0<owner["usedAt"]<first<=reply<started and len(closed)==1
            and closed[0]["step"]<started and closed[0]["reason"] in ("Miss","Guarded","Dodged")
            and owner["baitReplyLast"]!="Hit" and not owner.get("baitCounterReason")
            and len(events)==len(attacks)==len(signals)==1 and events[0]["step"]==started
            and events[0]["evidence"]==[owner["usedAt"],reply,version] and events[0]["tactic"]=="punish_recovery"
            and attacks[0]["step"]==started and attacks[0]["asset"]==signals[0]["actionAsset"]
            and any(r.get("player") and r.get("attack") and r["step"]==reply and r["actorVersion"]==version for r in rows)
            and not any(reply<s["step"]<started for s in duel["playerStarts"])):
        raise ValueError(("counter lacked a physical antecedent",name,i))
    return attacks[0]


def outcomes(name, rows, duel):
    """One denominator per ground opener. Repeated decisions remain visible in raw counts.

    Tally evidence only at the request. The actual following opener and the
    opponent's first reply to a retreat are used exclusively for review.
    """
    verify_defenses(rows,duel)
    forms = ("Fist", "Snap Kick", "Spin Kick", "Sweep Kick")
    starts = [e for e in duel["playerStarts"] if e["segment"] == 1 and e["form"] in forms]
    events = defaultdict(list)
    for event in duel["llm"]:
        if event["kind"] in ("style_executed", "bait_outcome") and event["tactic"] == "bait_step":
            events[event["requestId"], event["kind"]].append(event)
    grouped = defaultdict(list)
    for row in rows:
        replies = [o["reply"] for o in row["options"]]
        if SWITCH not in replies:
            continue
        number = row["openingNumber"]
        if number < 1 or number != sum(s["step"] <= row["step"] for s in starts):
            raise ValueError(("wrong period evidence", name, row["id"]))
        chosen = row["selection"]["reply"] in RESPONSES
        goal = label(row["observation"], replies)
        if not goal:
            raise ValueError(("ambiguous switch comparison", name, row["id"]))
        grouped[number].append((row, goal[1], chosen))
    for number, entries in sorted(grouped.items()):
        start = starts[number-1]
        following = starts[number] if number < len(starts) else None
        selected = [r for r, _, ok in entries if ok]
        due = [r for r, target, _ in entries if target in RESPONSES]
        due_ids = {r["id"] for r in due}
        used = [r for r in selected if r["usedAt"]]
        outcomes, counters = [], []
        for r in selected:
            actual = events[r["id"], "style_executed"]
            closed = events[r["id"], "bait_outcome"]
            if (len(actual) != int(bool(r["usedAt"])) or len(closed)>len(actual) or
                    actual and (actual[0]["step"]!=r["usedAt"] or r["used"]!="bait_step" or
                                following and r["usedAt"]>following["step"])):
                raise ValueError(("retreat not verified",name,r["id"]))
            if "baitSteps" in r:
                steps, metres, last = r["baitSteps"], r["baitMetres"], r["baitLastStep"]
                if (not math.isfinite(metres) or steps < 0 or metres < 0 or last < 0 or
                        bool(steps) != bool(actual) or bool(last) != bool(actual) or
                        (metres > 0) != bool(actual) or actual and
                        (last != r["usedAt"]+steps-1 or
                         (steps-1)*duel["fixedStepSeconds"] >= .60 or last > duel["step"])):
                    raise ValueError(("unsupported retreat distance or duration",name,r["id"]))
                if (closed and (r["baitOutcome"]!=closed[0]["reason"] or
                        r["baitWithDefense"]!=(closed[0]["basis"]=="with_defense")) or
                        not closed and r.get("baitOutcome")):
                    raise ValueError(("mismatched retreat verdict",name,r["id"]))
            if "baitCounterAt" in r:
                attack=counter(name,r,rows,duel,closed)
                if attack:
                    counters.append(attack)
            if not closed:
                if actual:
                    outcomes.append("unresolved")
                continue
            event = closed[0]
            verify_response(name,r,rows,duel,event,following)
            outcomes.append(event["reason"]+":"+event["basis"])
        decisions = [r for r, _, _ in entries]
        match = PERIOD.search(decisions[0]["observation"])
        if not match:
            raise ValueError("no prior history")
        yield dict(source=name, opener=number, step=start["step"], form=start["form"],
                   period=int(match[2]), streak=int(match[3]), available=len(entries), expected=len(due),
                   early=sum(target not in (*RESPONSES,BLOCK,DODGE) for _, target, _ in entries),
                   danger=sum(target in (BLOCK,DODGE) for _,target,_ in entries),
                   selected=len(selected), correct=sum(ok == (target in RESPONSES) for _,target,ok in entries),
                   exact=sum(r["selection"]["reply"]==target for r,target,_ in entries),
                   afterStep=sum(r["selection"]["reply"]==AFTER_STEP for r in selected),
                   stepForReturn=sum(r["selection"]["reply"]==AFTER_STEP for r in used),
                   defenses=sum(r.get("baitDefenses",0) for r in used),
                   protectedReturns=sum(r.get("baitDefenses",0)>0 and r.get("baitCounterAt",0)>0 for r in used),
                   returns=len(counters), returnHit=sum(r["strike"]=="Hit" for r in counters),
                   returnDamage=sum(r["damage"] for r in counters),
                   followups=sum(r.get("baitReplySegment",0)>1 for r in used),
                   simultaneous=sum(r.get("baitReplyStep")==r["usedAt"] for r in used),
                   firstReplyLoss=sum(r.get("baitReplyLoss",0) for r in used),
                   stops="|".join(r["baitCounterReason"] for r in used if r.get("baitCounterReason")),
                   dueSelected=sum(r["id"] in due_ids for r in selected),
                   applied=sum(bool(r["appliedAt"]) for r in selected), acted=len(used),
                   dueActed=sum(r["id"] in due_ids for r in used),
                   nextStep=following["step"] if following else 0,
                   nextForm=following["form"] if following else "",
                   changed=int(following["form"]!=start["form"]) if following else -1,
                   ids=" ".join(str(r["id"]) for r in decisions),
                   picked=" ".join(str(r["id"]) for r in selected),
                   executed=" ".join(str(r["id"]) for r in used),
                   reasons=" | ".join(r["interruption"] or r["verdict"] for r in selected if not r["usedAt"]),
                   blocked=" ".join(r.get("baitBlock","") for r in selected if not r["usedAt"] and r.get("baitBlock")),
                   travelCm=" ".join(str(round(r["baitMetres"]*100,1)) for r in used if "baitMetres" in r),
                   steps=" ".join(str(r["baitSteps"]) for r in used if "baitSteps" in r),
                   outcomes=" ".join(outcomes))


def total(rows):
    c = Counter()
    for r in rows:
        c.update({k:r[k] for k in ("available","expected","early","danger","selected",
                                  "correct","dueSelected","applied","acted","dueActed","exact",
                                  "afterStep","stepForReturn","defenses","protectedReturns","returns","returnHit","returnDamage",
                                  "followups","simultaneous","firstReplyLoss")})
        c["windows"] += 1
        c["selectedWindows"] += int(bool(r["selected"]))
        c["actedWindows"] += int(bool(r["acted"]))
        if r["expected"]:
            c["dueWindows"] += 1
            c["dueWindowsSelected"] += int(bool(r["dueSelected"]))
            c["dueWindowsActed"] += int(bool(r["dueActed"]))
            c[{-1: "unfinished",0:"stayed",1:"changed"}[r["changed"]]] += 1
        for stop in filter(None,r["stops"].split("|")):
            c["cancel:"+stop]+=1
        for outcome in r["outcomes"].split():
            c[outcome] += 1
    return dict(c)


def live(root, names, output):
    details, files = [], {}
    for name in names:
        folder = root/name/"match"
        result = audit(folder)
        if result["raw"] in files.values():
            raise ValueError("bout was counted twice")
        files[name] = result["raw"]
        src, = (folder/"MoveReports").glob("*.json")
        report = json.loads(src.read_text("utf-8-sig"))
        duel = json.loads((folder/"round.json").read_text("utf-8-sig"))
        if duel.get("droppedModelEvents") or duel.get("droppedPlayerStarts"):
            raise ValueError("incomplete attribution")
        details.extend(outcomes(name,report["moves"],duel))
    if not details:
        raise ValueError("no eligible opportunities")
    with output.open("x", encoding="utf-8-sig", newline="") as f:
        dest = csv.DictWriter(f, fieldnames=list(details[0]))
        dest.writeheader()
        dest.writerows(details)
    record = dict(bouts=files, summary=total(details))
    output.with_suffix(".json").write_text(json.dumps(record,indent=2),encoding="utf8")
    print(record["summary"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    sub = parser.add_subparsers(dest="mode", required=True)
    game = sub.add_parser("live")
    game.add_argument("root",type=Path)
    game.add_argument("output",type=Path)
    game.add_argument("names",nargs="+")
    test = sub.add_parser("score")
    for k in ("dataset","before","after","adapter","output"):
        test.add_argument(k,type=Path)
    test.add_argument("--reference",type=Path)
    test.add_argument("--probes",action="store_true")
    args = parser.parse_args()
    if args.mode == "live":
        live(args.root, args.names, args.output)
    else:
        rows = comparison(args.dataset,args.before,args.after,args.adapter,args.reference)
        evaluation = score(rows, args.probes)
        evaluation.update(reference=digest(args.reference) if args.reference else "base",
                          adapter=digest(args.adapter),dataset=digest(args.dataset),
                          logs=[digest(args.before),digest(args.after)])
        with args.output.open("x",encoding="utf8") as f:
            json.dump(evaluation,f,indent=2,ensure_ascii=False)
