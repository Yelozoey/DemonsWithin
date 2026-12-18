"""Audit combat windows and five editor-only memory policies in suite 17."""
import argparse
import csv
import json
from collections import Counter, defaultdict
from pathlib import Path
from statistics import mean

from duel_read_ranker import features, expired, NEW, STABLE, CHANGES
from duel_opener_ranker import PREFIX, OPTIONS, read, require, score, write
from duel_value import interval

MOVES = ("Quick", "Delayed", "Thrust", "Fist", "Snap", "Spin", "Sweep")
GAPS = ("1.6", "2.4", "3.2", "4.0")
ARMS = ("reads", "masked", "expiry", "opportunity", "probe")


def windows(source):
    with (source / "windows.csv").open(encoding="utf-8-sig") as stream:
        data = list(csv.DictReader(stream))
    grouped = defaultdict(dict)
    for row in data:
        key = row["attack"], row["gap"], row["defense"]
        t = int(row["delay"])
        require(t not in grouped[key] and row["result"] != "None", "Invalid or duplicate timing")
        grouped[key][t] = row
    report = {}
    for move in MOVES:
        item = report[move] = {}
        for gap in GAPS:
            idle = grouped[move, gap, "wait"][-1]
            guard = grouped[move, gap, "guard"][0]
            require(idle["clip"] == guard["clip"], "Different moves")
            entry = item[gap] = dict(first=idle["result"], steps=int(idle["step"]),
                 damage=int(idle["hpLost"]), pressure=float(idle["posture"]),
                 guard=guard["result"], chip=int(guard["hpLost"]), guardPressure=float(guard["posture"]),
                 travel=float(idle["advance"]))
            if gap in GAPS[:2]:
                for defense, result in [("parry","Parried"), ("mikiri","Mikiri"), ("dodge","Dodged")]:
                    tests = grouped[move, gap, defense]
                    require(set(tests) == set(range(33)), "Missing timing")
                    entry[defense] = [t for t, r in sorted(tests.items()) if r["result"] == result]
            if move != "Quick":
                for direction in ("back", "side"):
                    tests = grouped[move, gap, direction]
                    require(set(tests) == {0, 5, 10}, "Missing movement trial")
                    entry[direction] = [tests[t]["result"] for t in (0, 5, 10)]
    with (source / "follow.csv").open(encoding="utf-8-sig") as stream:
        follow = list(csv.DictReader(stream))
    require(len(data) == 1586 and len(follow) == 16 and
            {(int(x["style"]), x["gap"]) for x in follow} == {(i, g) for i in range(4) for g in GAPS},
            "Incomplete combat suite")
    with (source / "punish.csv").open(encoding="utf-8-sig") as stream:
        replies = list(csv.DictReader(stream))
    with (source / "chain.csv").open(encoding="utf-8-sig") as stream:
        chain = list(csv.DictReader(stream))
    require(len(chain) == 75 and {int(r["delay"]) for r in chain} == set(range(1, 76)),
            "Incomplete chain comparison")
    paired = {r["delay"]: r for r in replies if r["style"] == "0"}
    comparison = defaultdict(list)
    for row in chain:
        one = paired[row["delay"]]
        require(row["missStep"] == one["missStep"] and
                int(row["missStep"]) < int(row["secondStep"]) <= int(row["verdictStep"]) and
                int(row["pressStep"]) == int(row["missStep"]) + int(row["delay"]),
                "Changed first miss or missing continuation")
        comparison[one["result"] + "/" + row["result"]].append(int(row["delay"]))
    return dict(rules=(source/"rules.txt").read_text(encoding="utf-8-sig"), first=report,
                singleVsChain=dict(comparison),
                follow=follow, punish=punish_windows(replies, grouped["Fist", "4.0", "wait"][-1]["clip"]))


def punish_windows(rows, fist):
    grid = {(int(r["style"]), int(r["delay"])) for r in rows}
    require(len(rows) == 300 and grid == {(s, t) for s in range(4) for t in range(1, 76)},
            "Missing or duplicate reply")
    results = {}
    for row in rows:
        require(row["reply"] == fist and row["result"] in ("Hit", "Guarded", "Miss")
                and int(row["replyStep"]) >= int(row["missStep"]) + int(row["delay"])
                and int(row["taken"]) == 0, "Unexpected reply")
        result = results.setdefault(MOVES[3+int(row["style"])], {})
        result.setdefault(row["result"], []).append(int(row["delay"]))
    return results


def check_baseline(report):
    """Lock only the built-in cases we discuss, so intentional balance experiments can still be read."""
    require("version=builtin," in report["rules"], "Expected the built-in rules")
    for move, steps in zip(MOVES, (6, 14, 10, 11, 18, 17, 14)):
        r = report["first"][move]["1.6"]
        require(r["first"] == "Hit" and r["steps"] == steps, f"Changed contact time for {move}")
    for row in report["follow"]:
        require(row["first"] == "Hit" and row["result"] == ("Hit" if row["style"] == "0" else "Guarded"),
                "Changed follow-up against held guard")
    require(report["singleVsChain"] == {
        "Hit/Interrupted": list(range(1, 9)), "Hit/Hit": list(range(9, 66)),
        "Guarded/Hit": list(range(66, 76))}, "Fist counter timing changed")


def pick(row, prior, full, masked):
    name, gains = full
    h = row["history"]
    if row["arm"] == "masked" or row["arm"] == "expiry" and expired(row):
        return masked[0], masked[1], 0, False
    if row["arm"] not in ("opportunity", "probe") or "Mikiri" not in h["results"]:
        return name, gains, 0, False
    last = max(t for t, r in zip(h["ends"], h["results"]) if r == "Mikiri")
    recent = [r for r in prior if r["step"] > last]
    weight = min(1., len(recent) / 3.)
    blended = [a + (b-a)*weight for a, b in zip(gains, masked[1])]
    name = OPTIONS[blended.index(max(blended))] if max(blended) >= 1 else "original"
    probe = (row["arm"] == "probe" and len(recent) >= 2 and not any(r["probed"] for r in recent)
             and row["original"] != row["thrust"] and name != "thrust" and masked[0] == "thrust"
             and h["ends"][-1] == last and row["before"]["demon"]["health"] > 60)
    return ("thrust" if probe else name), blended, len(recent), probe


def audit(source, models):
    models = [read(models / (m + ".json")) for m in ("reads", "masked")]
    groups = defaultdict(dict)
    probes = []
    for line in (source / "loop.jsonl").read_text(encoding="utf-8-sig").splitlines():
        run = json.loads(line)
        arm, actions = run["arm"], run["decisions"]
        key = run["script"], run["policy"], run["variant"]
        require(arm in ARMS and arm not in groups[key], "Unexpected policy")
        groups[key][arm] = run
        for i, row in enumerate(actions):
            require(row["arm"] == arm and row["step"] == row["before"]["step"] and
                    (i == 0 or actions[i-1]["step"] < row["step"]), "Invalid decision")
            x = features(row)
            scores = [score(m, dict(row, x=x[:len(m["features"])])) for m in models]
            selected, gain, n, probe = pick(row, actions[:i], *scores)
            require(row["rankPick"] == selected and row[selected] == row["actual"] == row["selected"] and
                    row["probed"] == probe and row["opportunities"] == n and
                    abs(gain[0]-row["thrustGain"]) < .0001 and abs(gain[1]-row["delayedGain"]) < .0001,
                    "Policy did not execute as expected")
            if probe:
                probes.append(dict(script=key[0], policy=key[1], variant=key[2], step=row["step"],
                                   strike=row["strike"], index=i))
    seeds = range(608, 624)
    require(set(groups) == {(s,p,v) for s in STABLE+CHANGES for p in NEW for v in seeds}, "Missing case")
    for group in groups.values():
        require(set(group) == set(ARMS), "Missing comparison")
        first = group["reads"]["decisions"]
        for run in group.values():
            rows = run["decisions"]
            require(bool(rows) == bool(first) and (not rows or
                    all(first[0][k] == rows[0][k] for k in (*PREFIX, "history"))), "Unmatched opening")
        a, b = group["probe"], group["opportunity"]
        if not any(r["probed"] for r in a["decisions"]):
            require(all(a[k] == b[k] for k in ("playerHp","demonHp","steps")) and
                    [r["actual"] for r in a["decisions"]] == [r["actual"] for r in b["decisions"]],
                    "Diverged without a probe")
        else:
            i = next(i for i, r in enumerate(a["decisions"]) if r["probed"])
            require(all(a["decisions"][i][k] == b["decisions"][i][k] for k in (*PREFIX,"history")),
                    "Probe changed earlier history")
    report = {}
    for label, scripts in (("all", STABLE+CHANGES), *((k,(k,)) for k in STABLE+CHANGES)):
        sample = {k: g for k, g in groups.items() if k[0] in scripts}
        summary = report[label] = {}
        for arm in ARMS:
            chosen = [[r["actual"] for r in g[arm]["decisions"]] for g in sample.values()]
            total = sum(len(s) for s in chosen)
            pairs = sum(max(0,len(s)-1) for s in chosen)
            repeats = sum(x == y for s in chosen for x, y in zip(s,s[1:]))
            triples = sum(x == y == z for s in chosen for x,y,z in zip(s,s[1:],s[2:]))
            summary[arm] = dict(rounds=len(chosen), decisions=total, pairs=pairs, repeats=repeats, triples=triples,
                                moves=dict(Counter(x for s in chosen for x in s)))
            for base in ("reads","expiry","opportunity","masked"):
                def margin(g, key):
                    return g[key]["demonHp"] - g[key]["playerHp"]
                summary[arm][base] = interval([mean(margin(g,arm)-margin(g,base)
                        for k,g in sample.items() if k[2] == seed) for seed in seeds])
    return dict(summary=report, probes=probes)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--models", type=Path)
    parser.add_argument("--check-baseline", action="store_true", help="Check the 2026-12-14 built-in timings")
    args = parser.parse_args()
    report = windows(args.folder)
    if args.check_baseline:
        check_baseline(report)
    write(args.folder / "windows-report.json", report)
    if args.models:
        write(args.folder / "policies.json", audit(args.folder, args.models))
