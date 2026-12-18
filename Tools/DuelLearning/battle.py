"""Independent bout measurements, with answer, adoption, execution and damage kept separate."""
from pathlib import Path
import csv
import json
from collections import Counter
import argparse
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from duel_move_review import verify
from corpus import label, digest, portrait


def copy_outcomes(rows):
    """One broken imitation may be cited by many subsequent decisions.

    Count that source once. The first *executed* response to it and all
    executed responses are different denominators. Neither counts proposals.
    """
    broken = set()
    for r in rows:
        hit, plan = r.get("interruptedBy",0), r.get("originPlan",0)
        if (hit and plan and r.get("segment")==1 and r.get("strike")=="Interrupted"
                and rows[hit-1]["segment"]==2 and rows[plan-1]["used"]=="echo_pair"):
            broken.add(r["id"])
    decisions = [r for r in rows if r.get("pairBreak")]
    cited = {r["pairBreak"] for r in decisions}
    if not cited.issubset(broken):
        raise ValueError("Referenced interruption without an executed imitation")
    actions = sorted((r for r in decisions if r["usedAt"] and r["used"] in ("echo_pair","punish_recovery")),
                     key=lambda r: (r["usedAt"],r["id"]))
    first = {}
    counters = []
    for r in actions:
        first.setdefault(r["pairBreak"],r["used"])
        if r["used"] == "punish_recovery":
            counters.append(r)
    return dict(brokenPairs=len(broken), citedPairs=len(cited), mentions=len(decisions),
                rewardedCounters=len({r["counterProof"] for r in decisions if r.get("counterProof")}),
                reinforcedReads=sum(1 for r in decisions if r.get("counterProof")),
                firstCounter=sum(x=="punish_recovery" for x in first.values()),
                firstRepeat=sum(x=="echo_pair" for x in first.values()),
                noFollowUp=len(cited)-len(first), counterOrders=len(counters),
                counterHits=sum(r["linkedDamage"]>0 for r in counters),
                counterDamage=sum(r["linkedDamage"] for r in counters),
                repeatedOrders=len(actions)-len(counters))


def identity_check(answers, expected=None):
    """Older traces did not yet store a requested weight. Keep that field blank."""
    engines={a.get("weights") for a in answers}
    requested={a.get("requestedWeights") or "" for a in answers}
    if len(engines)!=1 or not next(iter(engines)):
        raise ValueError("mixed or missing actual weights")
    active=next(iter(engines))
    if len(requested)!=1 or requested not in ({""}, engines):
        raise ValueError("missing, mixed or fallback requested weights")
    if expected and active!=expected:
        raise ValueError("weight identity mismatch " + active)
    return active,next(iter(requested))


def audit(folder, expected=None):
    files = list((folder / "MoveReports").glob("*.json"))
    if len(files) != 1:
        raise ValueError("expected one finished report in " + str(folder))
    report = json.loads(files[0].read_text("utf-8-sig"))
    duel = json.loads((folder / "round.json").read_text("utf-8-sig"))
    s, errors = verify(report,duel)
    rows = report["moves"]
    p = report["portrait"]
    answers = [r["answer"] for r in rows]+[p["answer"]]
    try:
        actual_weights, requested_weights = identity_check(answers, expected)
    except ValueError as exc:
        errors.append(str(exc))
    if errors:
        raise ValueError((str(folder),errors))
    if s["recovered"] or any(r["answer"]["backend"] != "llama.cpp/vulkan" for r in rows):
        raise ValueError("Only live GPU answers can enter this comparison")
    scored = Counter()
    applied = Counter()
    chosen = Counter()
    used = Counter()
    for r in rows:
        selected = r["selection"]["reply"]
        target = label(r["observation"], [a["reply"] for a in r["options"]])
        if target:
            topic, goal = target
            scored["scorable"] += 1
            scored["match"] += int(selected == goal)
            scored[topic] += 1
            scored[topic+"Correct"] += int(selected == goal)
        chosen[selected] += 1
        if r["appliedAt"]:
            applied[r["selection"]["tactic"]] += 1
        if r["usedAt"]:
            used[r["used"]] += 1
    named = portrait(p)
    proposed = [r for r in rows if r["selection"]["tactic"] in ("leave_string","cover_string")]
    defenders = [r for r in proposed if r["usedAt"] and r["used"] == r["selection"]["tactic"]]
    stopped = Counter((r.get("interruption") or r["verdict"]) for r in proposed if not r["usedAt"])
    if len(proposed) != len(defenders) + sum(stopped.values()):
        raise ValueError("defensive action does not match the selected tactic")
    # Examine the player's next physical strike, not just the plan's text.
    outcomes = Counter()
    for row in defenders:
        after = next((x for x in duel["strikes"] if x["attacker"] == "Player"
                      and row["usedAt"] <= x["step"] < row["usedAt"]+40),None)
        outcomes[after["result"] if after else "NoStrike"] += 1
    enemy = [r for r in rows if not r["player"] and r["attack"]]
    linked = [r for r in enemy if r["originPlan"] or r["parentPlan"]]
    echoes = [r for r in rows if r["usedAt"] and (r["used"].startswith("echo_") or r["used"] in
              ("mirror_opener","guard_echo"))]
    seq = duel["sequenceReplies"]
    hit = [r for r in rows if r["player"] and r["attack"] and r["damage"] > 0]
    facts = dict(round=folder.parent.name,weights=actual_weights,steps=duel["step"],outcome=duel["outcome"],
        requested=requested_weights,startupMs=max(a.get("startupMs",0) for a in answers),
        startupAttempts=max(a.get("startupAttempts",0) for a in answers),
        startupIssue=next((a.get("startupIssue") for a in answers if a.get("startupIssue")),""),
        workerRecovery=sum(bool(a.get("failover")) for a in answers),
        playerHP=duel["playerHealth"],demonHP=duel["demonHealth"],
        dealt=duel["playerMaxHealth"]-duel["playerHealth"],received=duel["demonMaxHealth"]-duel["demonHealth"],
        hitsDealt=sum(r["damage"]>0 for r in enemy), hitsReceived=len(hit),
        playerOpeners=p["openers"],earnedChases=p["liftChances"],chases=p["pursuits"],
        requests=s["requests"],valid=s["valid"],inTime=s["inTime"],adopted=s["adopted"],used=s["executed"],
        p50=s["totalMedian"],p95=s["totalP95"],maximum=s["totalMax"],waitingP95=s["waitingMsP95"],
        linked=len(linked),linkedDamage=sum(r["damage"] for r in linked),
        coverOrders=used["cover_string"],escapeOrders=used["leave_string"],
        defenseProposed=len(proposed),defenseAdopted=sum(r["appliedAt"]>0 for r in proposed),
        emergencyOverride=stopped["Emergency defense"],postureBroken=stopped["Posture broken"],
        superseded=stopped["New move read"],defenseNotUsed=dict(stopped),
        guarded=outcomes["Guarded"],dodged=outcomes["Dodged"],defenseHit=outcomes["Hit"],
        defenseNoStrike=outcomes["NoStrike"],echoOrders=len(echoes),echoHits=sum(r["linkedDamage"] > 0 for r in echoes),
        echoDamage=sum(r["linkedDamage"] for r in echoes),sequenceOrders=len(seq),
        sequenceFinished=sum(r["started"]==r["expected"] and r["expected"]>0 for r in seq),
        sequencePunished=sum(r["punished"] for r in seq),sequenceHit=sum(r["hit"]>0 for r in seq),
        sequenceLeft=sum(r["direction"]=="Left" for r in seq),sequenceRight=sum(r["direction"]=="Right" for r in seq),
        echoPair=used["echo_pair"],baitStep=used["bait_step"],linkedOpener=used["mirror_opener"])
    for c in ["scorable","match","reassess","cover","escape","pursuit","lift","opener","orbit","pair","stride","delay","change","cooldown","forecast_return","forecast_swap"]:
        facts[c]=scored[c]
        if c not in ("scorable","match"):
            facts[c+"Correct"]=scored[c+"Correct"]
    facts.update(copy_outcomes(rows))
    waits = [r for r in rows if r.get("pairWaitFrom")]
    facts.update(waitedForBeat=len(waits), playedAfterWait=sum(r["usedAt"]>0 for r in waits),
                 waitingDamage=sum(r["linkedDamage"] for r in waits))
    facts.update(portrait=p["selected"],portraitTarget=named[1] if named else "",
                 raw=digest(files[0]),events=digest(folder/"round.json"))
    return facts


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("runs", type=Path)
    parser.add_argument("models", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument("trials", nargs="+", help="folder=base or folder=adapter-id")
    args = parser.parse_args()
    verified = []
    for trial in args.trials:
        name,model=trial.split("=")
        expected = "base" if model=="base" else digest(args.models/model/"duel.gguf")
        f = audit(args.runs/name/"match",expected)
        if any(row["raw"]==f["raw"] for row in verified):
            raise ValueError("duplicate recording " + name)
        verified.append(f)
    with args.out.open("w",encoding="utf-8-sig",newline="") as file:
        writer = csv.DictWriter(file,fieldnames=list(verified[0]))
        writer.writeheader()
        for f in verified:
            name=f["round"]
            writer.writerow(f)
            print(name, str(f["valid"])+"/"+str(f["requests"]), "time", f["p50"], f["p95"], f["maximum"],
                  "matched",f["match"],f["scorable"],"echoes",f["echoOrders"],f["echoHits"],
                  "defend",f["guarded"],f["dodged"],f["defenseHit"],
                  "hp",f["dealt"],f["received"], f["portrait"])


if __name__ == "__main__":
    main()

