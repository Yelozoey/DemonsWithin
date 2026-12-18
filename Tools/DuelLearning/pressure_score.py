"""Ground-string handoff, measured from real contact to a real next attack.

This retrospective metric does not tell the controller which was the last
strike. A new opener or the end of the bout censors the previous window.
"""
import argparse
from collections import Counter
import csv
import json
from pathlib import Path

from battle import audit


POSE = ("locked", "airborne", "unsafePose", "far", "close")
CHOICE = ("trying", "moving", "guarding", "still")
AUX = ("spent", "timing", "waiting")
CONTACT = ("Hit", "Guarded")


def check_window(w, target, last, count, cap):
    if not w:
        return {}
    if (w["version"] != target["actorVersion"] or w["segment"] != target["segment"]
            or w["result"] != last["result"] or w["contact"] != last["step"]):
        raise ValueError("unexpected pressure source")
    n = w["sampled"]
    if (not 0 <= n <= min(cap, count) or any(w[k] < 0 for k in POSE + CHOICE + AUX)
            or sum(w[k] for k in POSE) != n
            or sum(w[k] for k in CHOICE) != w["close"]
            or w["spent"] + w["timing"] > w["close"] or w["waiting"] > w["close"]):
        raise ValueError("inconsistent pressure frames")
    free = n - w["locked"] - w["airborne"]
    for k, total in (("freeAt",free),("closeAt",w["close"]),("firstGuard",w["guarding"]),("firstIntent",w["trying"])):
        if not ((total == 0 and w[k] == 0) or (total > 0 and w["contact"] < w[k] <= w["contact"] + n - total + 1)):
            raise ValueError("invalid pressure timestamp " + k)
    if w["close"] and (w["freeAt"] > w["closeAt"] or w["pose"] not in ("Ready","Recovery")
                       or any(0 < w[k] < w["closeAt"] for k in ("firstGuard","firstIntent"))):
        raise ValueError("invalid response pose")
    return {k:w[k] for k in ("sampled","freeAt","closeAt","closeCm","pose","firstChoice",
                               "firstGuard","firstIntent") + POSE + CHOICE + AUX}


def episodes(name, report, duel, require=False):
    if duel.get("droppedStrikes") or duel.get("droppedPlayerStarts"):
        raise ValueError("incomplete bout")
    dt = duel["fixedStepSeconds"]
    cap = round(.8/dt)
    last_step = duel["step"]
    windows = report.get("contactWindows", [])
    by_step = {w["contact"]: w for w in windows}
    if len(windows) != len(by_step):
        raise ValueError("duplicate contact sample")
    attacks = [r for r in report["moves"] if r["attack"]]
    player = [r for r in attacks if r["player"]]
    demon = [r for r in attacks if not r["player"]]
    if [(r["step"],r["segment"]) for r in player] != [(s["step"],s["segment"]) for s in duel["playerStarts"]]:
        raise ValueError("attack report does not match player starts")
    starts = [i for i,x in enumerate(player) if x["segment"] == 1] + [len(player)]
    for i, stop in zip(starts, starts[1:]):
        chain = player[i:stop]
        if len(chain) < 2:
            continue
        begin, final = chain[0], chain[-1]
        next_start = player[stop]["step"] if stop < len(player) else last_step+1
        contacts = [s for s in duel["strikes"] if s["attacker"] == "Player"
                    and begin["step"] <= s["step"] < next_start
                    and s["space"] == "Ground" and s["result"] in CONTACT]
        if not contacts or not any(x["result"] == "Hit" for x in contacts):
            continue
        last = contacts[-1]
        t = last["step"]
        if t < final["step"]:
            continue  # The final attack never connected, or was an air action.
        after = next((r for r in demon if r["step"] > t), None)
        action = after["step"] if after else last_step+1
        prior = [r for r in demon if begin["step"] <= r["step"] <= t]
        interrupted = [r for r in prior if r["strike"] == "Interrupted"
                       and any(p["id"] == r["interruptedBy"] for p in chain)]
        cutoff = min(action, next_start, t+cap+1)
        traded = any(x["attacker"] != "Player" and t <= x["step"] < cutoff
                     and x["result"] in CONTACT for x in duel["strikes"])
        revived = action < next_start and action <= t + cap
        reason = ("exchange" if traded else "replied" if revived else
                  "new" if next_start <= last_step and next_start <= t + cap else
                  "slow" if last_step - t >= cap else "end")
        w = by_step.get(t)
        if require and not w:
            raise ValueError(f"{name} no decision sample for ground contact at {t}")
        record = check_window(w, final, last, min(action, next_start, last_step)-t, cap)
        yield dict(bout=name, opener=begin["step"], moveId=begin["id"], segments=len(chain),
                   contacts=len(contacts), final=t, finalMove=final["id"], result=last["result"],
                   verdict=reason, nextPlayer=next_start if next_start <= last_step else 0,
                   nextDemon=action if after else 0, previousAttacks=len(prior), stopped=len(interrupted),
                   previousInterrupted=sum(r["strike"] == "Interrupted" for r in prior),
                   beforeNextMs=round((action-t)*dt*1000) if action < next_start else -1,
                   answerResult=after["strike"] if revived and not traded else "",
                   answerDamage=after["damage"] if revived and not traded else 0, **record)


def restored(name, report, duel):
    """Check each offered retry, including windows before a subsequent link.

    A decision predates both motor steps. A simultaneous new opener can reset
    the memory after the decision, so an uncredited attack is kept separate.
    """
    attacks = [r for r in report["moves"] if r["attack"]]
    player = [r for r in attacks if r["player"]]
    demon = [r for r in attacks if not r["player"]]
    if [(r["step"],r["segment"]) for r in player] != [(s["step"],s["segment"]) for s in duel["playerStarts"]]:
        raise ValueError("lost player attack")
    ground = {s["step"]:s for s in duel["strikes"] if s["attacker"]=="Player" and
              s["space"]=="Ground" and s["result"] in CONTACT}
    spent=set()
    dt=duel["fixedStepSeconds"]
    for window in report.get("contactWindows",[]):
        start,hit,first,last,used = (window.get(k,0) for k in
                                   ("retryFirst","retryHit","retryAt","retryLast","retryTaken"))
        if not any((start,hit,first,last,used)):
            continue
        contact=window["contact"]
        if (not 0 < start <= hit <= contact < first <= last <= min(duel["step"],contact+window["sampled"])
                or not .15989 <= (first-contact)*dt <= (last-contact)*dt <= .68011
                or (last-hit)*dt > 4.2001 or used not in (0,last) or start in spent):
            raise ValueError(("invalid retry timeline",name,window))
        chain=[r for r in player if start<=r["step"]<=contact]
        if (len(chain)<2 or chain[0]["step"]!=start or
                [r["segment"] for r in chain]!=list(range(1,len(chain)+1))
                or any(contact<r["step"]<last for r in player)
                or any(contact<t<last for t in ground)):
            raise ValueError(("not the same ground string",name,contact))
        if (ground.get(hit,{}).get("result")!="Hit" or contact not in ground or
                not window["closeAt"] or window["closeAt"]>first):
            raise ValueError(("missing contact or opening",name,contact))
        check_window(window,chain[-1],ground[contact],duel["step"]-contact,round(.8/dt))
        source=next(r for r in reversed(chain) if r["step"]<=hit)
        lost=[r for r in demon if r["step"]<=hit and r["strike"]=="Interrupted"
              and r["resolvedAt"]==hit and r["interruptedBy"]==source["id"] and r["damage"]==0]
        if len(lost)!=1 or any(hit<r["step"]<last for r in demon):
            raise ValueError(("unverified interruption",name,start,hit))
        same_step=any(r["step"]==last for r in player)
        action=next((r for r in demon if r["step"]==last),None)
        if used:
            if not action or not window["trying"]:
                raise ValueError(("missing execution",name,used))
            spent.add(start)
        yield dict(bout=name,opener=start,openerId=chain[0]["id"],lostId=lost[0]["id"],
                   interruptedBy=source["id"],interruptedAt=hit,contact=contact,segment=len(chain),
                   firstOffer=first,lastOffer=last,started=used,simultaneous=same_step,
                   otherAttack=action["id"] if action and not used else 0,
                   elapsedMs=round((used-contact)*dt*1000) if used else 0,
                   actionId=action["id"] if used else 0,planId=action.get("originPlan",0) if used else 0,
                   result=action["strike"] if used else "",damage=action["damage"] if used else 0)


def retry_summary(rows):
    accepted=[r for r in rows if r["started"]]
    keys={(r["bout"],r["opener"]) for r in accepted}
    if len(accepted)!=len(keys):
        raise ValueError("repeated retry in one string")
    return dict(strings=len({(r["bout"],r["opener"]) for r in rows}),windows=len(rows),
                started=len(accepted),simultaneous=sum(r["simultaneous"] for r in accepted),
                other=sum(bool(r["otherAttack"]) for r in rows),
                withPlan=sum(r["planId"]>0 for r in accepted),
                results=Counter(r["result"] for r in accepted),
                damage=sum(r["damage"] for r in accepted))


def summarize(rows):
    late = [r for r in rows if r["verdict"] == "slow"]
    scored = [r for r in late if r.get("sampled")]
    return dict(count=len(rows), outcomes=Counter(r["verdict"] for r in rows),
                lateAfterInterrupted=sum(r["previousInterrupted"] > 0 for r in late),
                lateVerifiedStops=sum(r["stopped"] > 0 for r in late),
                lateMeasured=len(scored), lateClose=sum(r["close"]>0 for r in scored),
                lateSpent=sum(r["spent"]>0 for r in scored),
                lateQuiet=sum(r["still"]>=10 for r in scored),
                lateFrames={k:sum(r[k] for r in scored) for k in POSE+CHOICE+AUX},
                replyHit=sum(r["answerResult"]=="Hit" for r in rows),
                replyDamage=sum(r["answerDamage"] for r in rows))


def run(root, paths, output, require):
    sources, rows, retries = {}, [], []
    for name in paths:
        folder = root / name / "match"
        proof = audit(folder)
        if proof["raw"] in sources.values():
            raise ValueError("duplicate bout")
        sources[name] = proof["raw"]
        src, = (folder / "MoveReports").glob("*.json")
        report = json.loads(src.read_text("utf-8-sig"))
        duel = json.loads((folder / "round.json").read_text("utf-8-sig"))
        rows.extend(episodes(name, report, duel, require))
        retries.extend(restored(name, report, duel))
    if not rows:
        raise ValueError("missing episodes")
    with output.open("x", encoding="utf-8-sig", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=list(dict.fromkeys(k for r in rows for k in r)))
        writer.writeheader()
        writer.writerows(rows)
    result = dict(sources=sources, summary=summarize(rows), retry=retry_summary(retries), retryWindows=retries)
    if retries:
        with output.with_name(output.stem+"-retry.csv").open("x", encoding="utf-8-sig", newline="") as f:
            writer=csv.DictWriter(f, fieldnames=list(retries[0]))
            writer.writeheader()
            writer.writerows(retries)
        print("retries",result["retry"])
    with output.with_suffix(".json").open("x", encoding="utf8") as f:
        json.dump(result, f, indent=2)
    print(result["summary"])


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("root", type=Path)
    ap.add_argument("output", type=Path)
    ap.add_argument("names", nargs="+")
    ap.add_argument("--require", action="store_true")
    args = ap.parse_args()
    run(args.root, args.names, args.output, args.require)
