"""Review Unity reply decisions across paired, controlled model and uninterrupted model trials."""
import argparse
import collections
import csv
import json
from pathlib import Path


def check(ok, detail):
    if not ok:
        raise ValueError(detail)


def rows(path):
    with path.open(encoding="utf-8-sig", newline="") as source:
        return list(csv.DictReader(source))


def segments(folder):
    results = {}
    groups = {}
    for name in ("prior", "candidate", "wide", "held-prior", "held"):
        batch = rows(folder / (name + ".csv"))
        groups[name] = grouped = collections.defaultdict(list)
        for row in batch:
            grouped[row["script"]].append(row)
            check(row["legacy"] == "False" and
                  0 <= int(row["confirmed"]) <= int(row["rush"]) <= int(row["reads"]), "Invalid commitment")
        expected = {"lateBait", "slowRush"} if name.startswith("held") else {
            "guard", "strafe", "retreat", "rush", "wait", "switch", "circleReply", "stepOut", "stepBait"}
        check(set(grouped) == expected, "Missing script")
        results[name] = {}
        for script, items in grouped.items():
            check(sorted(int(x["seed"]) for x in items) == list(range(8)), "Unpaired segment")
            results[name][script] = {key: sum(int(x[key]) for x in items)
                                     for key in ("reads", "rush", "confirmed", "dealt", "taken")}
    for script in groups["prior"]:
        if script != "stepOut":
            check(groups["prior"][script] == groups["candidate"][script], "Unexpected change in " + script)
    check(results["candidate"]["stepOut"]["confirmed"] > results["prior"]["stepOut"]["confirmed"],
          "No additional second punches")
    reasons = rows(folder / "prior-reads.csv")
    check(len(reasons) == sum(item["reads"] for item in results["prior"].values()), "Missing prior read")
    results["priorChoices"] = dict(collections.Counter(x["nextAction"] for x in reasons))
    return results


def trial(folder, name):
    with (folder / (name + ".jsonl")).open(encoding="utf-8-sig") as src:
        events = [json.loads(line) for line in src]
    starts = [x for x in rows(folder / "starts.csv") if x["scenario"] == name]
    by_id = collections.defaultdict(list)
    for event in events:
        by_id[event["requestId"]].append(event)
    report = []
    for i, records in by_id.items():
        if not i:
            continue
        def first(kind):
            return next((x for x in records if x["kind"] == kind), {})
        req = first("request")
        check(req, f"{name} missing request {i}")
        context = json.loads(req["modelContext"])
        read = context.get("afterMiss", {})
        offered = any(x["goal"] == "catch_rush" for x in context["goals"])
        selected = first("selected")
        chose = selected.get("goal") == "catch_rush"
        if offered:
            check(read.get("pattern") == "rush" and read["consecutiveRush"] >= 2, "Insufficient evidence")
            if read.get("stepIn"):
                check(read["consecutiveRush"] >= 3, "Stepping in without a third observation")
        if chose:
            check(offered, "Selection outside schema")
        applied = first("strategy_applied")
        used = [e for e in records if e["kind"] == "used" and e["tactic"] == "double_fist"]
        actual = [x for x in starts if x["plan"] == str(i) and x["branch"] == "double_fist"]
        check(len(used) == len(actual) <= 1, "Duplicate or missing opener")
        second = False
        if actual:
            opener = actual[0]
            check(chose and applied and "double_fist" in selected["branches"] and opener["source"] == "LlmPlan"
                  and opener["clip"] == "Lucy_Fist05_1_Root" and int(opener["step"]) == used[0]["step"]
                  and req["step"] <= selected["step"] <= applied["step"] <= used[0]["step"], "Bad credit")
            following = starts[starts.index(opener) + 1:][:1]
            second = bool(following and following[0]["parent"] == str(i)
                          and following[0]["clip"] == "Lucy_Fist05_2_Root")
        report.append(dict(request=i, step=req["step"], distance=context.get("endMetres"), read=read, offered=offered,
                           goal=selected.get("goal"), branches=selected.get("branches"),
                           latencyMs=selected.get("latencyMs", first("rejected").get("latencyMs")),
                           applied=bool(applied), rejected=first("rejected").get("reason"),
                           canceled=first("canceled").get("reason"),
                           closed=first("action_not_started").get("basis"),
                           approached=any(e["kind"] == "used" and e["tactic"] == "chase_far" for e in records),
                           opener=bool(actual), second=second))
    check(report, "Empty model trial")
    return report


def audit(paired, controlled, continuous):
    compare = segments(paired)
    model = {name: trial(controlled, name) for name in ("near", "approach", "stepIn", "change", "hold")}
    check(any(x["second"] for name in ("near", "stepIn") for x in model[name]), "No model follow-up")
    check(all(not x["opener"] for name in ("change", "hold") for x in model[name]), "Invalidated read executed")
    check(all(not x["offered"] for x in model["hold"]), "No-rush misread")
    check(any(x["rejected"] == "Strategy premise changed" for x in model["change"]), "No stale reply exercised")
    for x in model["approach"]:
        if x["opener"]:
            check(x["approached"] and not x["read"]["stepIn"], "Skipped approach")
    sessions = {name: trial(continuous, name) for name in ("stepOut", "stepBait")}
    return dict(paired=compare, controlled=model, continuous=sessions)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for label in ("paired", "controlled", "continuous"):
        parser.add_argument(label, type=Path)
    args = parser.parse_args()
    print(json.dumps(audit(args.paired, args.controlled, args.continuous), indent=2, ensure_ascii=False))
