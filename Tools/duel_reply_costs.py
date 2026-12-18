"""Audit controlled pairs, uninterrupted local rounds and optional live-model logs separately."""
import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path

from duel_reply_review import check, rows, trial


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def paired(data):
    groups = defaultdict(dict)
    for row in data:
        key = (row["gap"], row["retreat"], int(row["delay"]))
        policy = row["policy"]
        check(policy not in groups[key], f"Duplicate {key} {policy}")
        groups[key][policy] = row
    check(groups, "No pairs")
    summary = defaultdict(lambda: defaultdict(Counter))
    in_range = defaultdict(lambda: defaultdict(Counter))
    for key, group in groups.items():
        check(set(group) == {"commit", "confirm", "guard", "wait"}, f"Incomplete {key}")
        check(len({(r["first"], r["miss"]) for r in group.values()}) == 1, f"Different opener {key}")
        if group["wait"]["first"] != "Miss":
            continue
        delay = key[2]
        name = "none" if not delay else "early" if delay <= 8 else "late" if delay <= 32 else "veryLate"
        for policy, row in group.items():
            first, second, press, answer, dealt, taken = (int(row[k]) for k in
                ("miss", "second", "press", "answer", "dealt", "taken"))
            check(first > 0 and (press == first + delay if delay else press == 0), f"Wrong press {key}")
            check(not answer or answer >= press > 0, f"Impossible reply {key}")
            if policy == "confirm" and second:
                check(first < answer < second and answer - first <= 8, "Unobserved reply")
            if policy in ("guard", "wait"):
                check(not second, "Unexpected follow-up")
            check(not dealt or second and row["result"] == "Hit", "Damage without a hit")
            costs = dict(n=1, answers=bool(answer), second=bool(second), hits=bool(dealt),
                         hurt=bool(taken), dealt=dealt, taken=taken, net=dealt-taken)
            summary[name][policy].update(costs)
            if float(key[0]) <= 3.2:
                in_range[name][policy].update(costs)
    return dict(pairs=len(groups), misses=summary, withinDistance=in_range)


def inspect_round(data):
    check(not data["droppedMissReplies"] and not data["droppedStrikes"], "Truncated round")
    samples = {}
    predictions = []
    for event in data["missReplies"]:
        miss = event["miss"]
        check(miss not in samples and miss > 0, "Duplicate observation")
        samples[miss] = event
        if not event["observed"]:
            check(event["status"] in ("cancelled", "pending"), "Lost sample")
            continue
        check(event["observed"] > miss, "Same-step response")
        if event["previous"]:
            check(event["previous"] in samples and event["previous"] < miss, "Missing previous sample")
        if event["eligible"]:
            check(event["streak"] >= 2 and not event["rechecking"] and event["previous"], "Untrusted pair")
        if event.get("parryLock"):
            check(not event["eligible"] and not event.get("committed"), "Suspended prediction")
        if not event.get("committed", event.get("gate") == "double_fist" and event.get("source") in ("LlmPlan", "ExpectRush")):
            continue
        start, second, end = event["start"], event["second"], event["end"] or data["step"]
        check(event["eligible"] and start > event["observed"] and start <= end, "Unqualified start")
        check(event["actual"] == "Lucy_Fist05_1_Root", "Wrong opener")
        if "stepIn" in event:
            check(event["fistInRange"] or event["stepIn"] and event["streak"] >= 3 and event["metres"] <= 3.201,
                  "Out of reach")
        check(not second or start < second <= end and event["planId"] == event["parentPlanId"], "Bad follow-up")
        check(not event["secondResult"] or second, "Phantom outcome")
        for step, result in ((start, event["firstResult"]), (second, event["secondResult"])):
            if result:
                check(any(s["attacker"] == "Demon" and step <= s["step"] <= end and s["result"] == result
                          and (step == second or not second or s["step"] < second)
                          for s in data["strikes"]), "Strike mismatch")
        predictions.append(event)
    return samples, predictions


def counts(events, starts):
    return Counter(observations=sum(bool(x["observed"]) for x in events.values()),
                   pairs=sum(x["eligible"] for x in events.values()),
                   withheld=sum(x["streak"] >= 2 and x["rechecking"] for x in events.values()),
                   starts=len(starts), second=sum(bool(x["second"]) for x in starts),
                   hits=sum(x["secondResult"] == "Hit" for x in starts),
                   parried=sum(x["status"] == "countered" for x in starts),
                   locked=sum(bool(x.get("parryLock")) for x in events.values()),
                   hurt=sum(x["taken"] > 0 for x in starts))


def continuous(folder):
    out = {}
    for variant in ("ae", "af"):
        result = defaultdict(Counter)
        seen = set()
        for row in rows(folder / (variant + ".csv")):
            script, seed = row["script"], int(row["seed"])
            check((script, seed) not in seen, "Duplicate round")
            seen.add((script, seed))
            stats = counts(*inspect_round(read(folder / f"{variant}-{script}-{seed}.json")))
            check(stats["starts"] == int(row["rush"]) and stats["second"] == int(row["confirmed"]),
                  f"Commitment mismatch {script} {seed}")
            stats.update(dealt=int(row["dealt"]), taken=int(row["taken"]))
            result[script].update(stats)
        check(seen == {(s, i) for s in ("stepOut", "stepBait", "cycle", "switchBack", "lateCycle", "parryFist", "parryOnce")
                       for i in range(8)}, "Missing rounds")
        out[variant] = result
    return out


def deltas(folder):
    def keyed(name):
        return {(r["script"], r["seed"]): r for r in rows(folder / (name + ".csv"))}
    before, after = keyed("ae"), keyed("af")
    check(before.keys() == after.keys(), "Missing baseline")
    by_script = defaultdict(dict)
    for (script, seed), old in before.items():
        new = after[script, seed]
        dealt = int(new["dealt"]) - int(old["dealt"])
        taken = int(new["taken"]) - int(old["taken"])
        by_script[script][seed] = dict(dealt=dealt, taken=taken, net=dealt-taken, identical=old == new)
    return by_script


def live(folder, script):
    samples, starts = inspect_round(read(folder / (script + "-round.json")))
    requests = trial(folder, script)
    report = counts(samples, starts)
    distinct = set()
    for req in requests:
        if not req["offered"]:
            continue
        snap = req["read"]
        pair = snap["previousMiss"], snap["lastMiss"]
        event = samples[pair[1]]
        check(event["previous"] == pair[0] and event["eligible"] and event["observed"] <= req["step"],
              "Model used stale evidence")
        distinct.add(pair)
        report.update(offers=1, selections=req["goal"] == "catch_rush")
        if req["opener"]:
            check(event in starts and event["planId"] == req["request"] and bool(event["second"]) == req["second"],
                  "Model not linked to actual start")
    report.update(requests=len(requests), uniqueOffers=len(distinct),
                  modelStarts=sum(x["opener"] for x in requests), modelSeconds=sum(x["second"] for x in requests))
    return report


def controlled_model(folder):
    records = {s: trial(folder, s) for s in ("near", "approach", "stepIn", "hold", "change", "baitPair", "rebuilt")}
    for name in ("hold", "baitPair"):
        check(all(not r["offered"] and not r["opener"] for r in records[name]), "Unsafe offer")
    check(all(r["read"]["rechecking"] and r["read"]["consecutiveRush"] == 2
              for r in records["baitPair"]), "Missing contradiction")
    check(any(r["read"]["consecutiveRush"] == 3 and not r["read"]["rechecking"]
              and r["second"] for r in records["rebuilt"]), "No recovery")
    check(all(not r["opener"] for r in records["change"]), "Stale execution")
    return {s: [(r["offered"], r["goal"], r["opener"], r["second"], r["latencyMs"]) for r in rs]
            for s, rs in records.items()}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("local", type=Path)
    parser.add_argument("model", type=Path, nargs="?")
    parser.add_argument("controlled", type=Path, nargs="?")
    args = parser.parse_args()
    comparisons = rows(args.local / "paired.csv")
    keys = {(float(r["gap"]), int(r["retreat"]), int(r["delay"])) for r in comparisons}
    check(keys == {(g, t, d) for g in (2.6, 3.2, 3.6, 4, 4.2) for t in (-12, 0, 4, 8)
                   for d in (1, 3, 5, 7, 8, 9, 11, 14, 18, 24, 32, 40, 48, 56, 64, 0)}, "Incomplete sweep")
    result = dict(controlled=paired(comparisons), continuous=continuous(args.local), deltas=deltas(args.local))
    if args.model:
        result["live"] = {s: live(args.model, s) for s in ("stepOut", "stepBait")}
    if args.controlled:
        result["controlledModel"] = controlled_model(args.controlled)
    print(json.dumps(result, indent=2))
