"""Estimate the value of one legal action switch and audit a frozen editor policy."""
import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path
import random
import statistics

from duel_payoff import ARMS, PREFIX, PROFILES, pair_runs
from duel_lab import read

HISTORY = (("m03/payoff.json", 48, False, 10), ("m03/counter.json", 80, True, 10),
           ("n02/counter.json", 112, True, 14))


def check_cases(data, rows, first, counter, delay):
    if (data.get("counter") != counter or data.get("first", first) != first
            or data.get("maxDelay", delay) != delay or abs(data["delta"] - .02) > .00001
            or len(rows) != 128 or {(row["policy"], row["variant"]) for row in rows} !=
            {(k, i) for k in PROFILES for i in range(first, first + 32)}):
        raise ValueError("Unexpected cohort or missing matched rounds")


def historical(root):
    rows = []
    for path, first, counter, delay in HISTORY:
        data = read(root / path)
        cohort = list(pair_runs(data["runs"]))
        check_cases(data, cohort, first, counter, delay)
        rows.extend(cohort)
    return rows


def interval(values):
    # Draw whole opening numbers, keeping correlated reaction scripts in the same block.
    rng = random.Random(1214)
    n = len(values)
    means = sorted(sum(rng.choices(values, k=n)) / n for _ in range(4000))
    return dict(mean=round(statistics.mean(values), 3), low=round(means[100], 3),
                high=round(means[3899], 3))


def estimate(rows):
    groups = defaultdict(list)
    for row in rows:
        if row["step"]:
            groups[row["original"], row["forecast"]].append(row)
    rules = []
    for (original, forecast), cases in sorted(groups.items()):
        blocks = defaultdict(list)
        for case in cases:
            blocks[case["variant"]].append(case["net120"])
        stats = {}
        for arm in ("thrust", "delayed"):
            stats[arm] = interval([statistics.mean(v[arm] - v["original"] for v in block)
                                   for block in blocks.values()])
        # Conservative diagnostic, not a statistical guarantee or a learned game rule.
        pick = max(stats, key=lambda name: (stats[name]["low"], stats[name]["mean"]))
        if len(blocks) < 8 or stats[pick]["low"] <= 0:
            pick = "original"
        rules.append(dict(original=original, forecast=forecast, groups=len(blocks),
                          cases=len(cases), pick=pick, **stats))
    return dict(version=1, history=len(rows), active=sum(bool(row["step"]) for row in rows),
                horizon=120, minGroups=8, rules=rules)


def choose(model, original, forecast):
    return next((rule["pick"] for rule in model["rules"]
                 if rule["original"] == original and rule["forecast"] == forecast), "original")


def verify_choice(model, group, row):
    if set(group) != set(ARMS) | {"value"}:
        raise ValueError("Expected exactly five arms")
    pick = choose(model, row["original"], row["forecast"]) if row["step"] else "original"
    actual, paired = group["value"], group[pick]
    fields = (*PREFIX, "selected", "actual", "net60", "net120", "ticks", "response", "status",
              "finalDemon", "finalPlayer", "damageTaken", "counterInputs", "counterStarts")
    if any(actual[k] != paired[k] for k in fields):
        raise ValueError(f"Value policy execution mismatch: {row['policy']} {row['variant']}")
    row["pick"] = pick
    for horizon in ("net60", "net120"):
        row[horizon]["value"] = actual[horizon]
    row["taken"]["value"] = actual["damageTaken"]
    row["moves"] = {a: v["actual"] for a, v in group.items()}


def profile(record, title):
    fields = ("startStep", "endStep", "responseStep", "status", "response", "result",
              "distance", "startMetres", "opener", "clip", "windupSeconds")
    if record.get("droppedOpportunities") or not record["fixedStepSeconds"] > 0:
        raise ValueError("Incomplete profile")
    return dict(title=title, matchId=record["matchId"], step=record["step"],
                hasOpenOpportunity=record.get("hasOpenOpportunity", False),
                fixedStepSeconds=record["fixedStepSeconds"],
                opportunities=[{k: v.get(k) for k in fields} for v in record["opportunities"]])


def audit(folder, model, counter):
    data = read(folder / ("counter.json" if counter else "payoff.json"))
    prefix = "counter" if counter else "passive"
    groups = defaultdict(dict)
    for run in data["runs"]:
        group = groups[run["policy"], run["variant"]]
        if run["arm"] in group:
            raise ValueError("Duplicate arm")
        group[run["arm"]] = run
    rows = list(pair_runs(r for r in data["runs"] if r["arm"] != "value"))
    check_cases(data, rows, 176, counter, 12)
    if len(groups) != len(rows):
        raise ValueError("Unpaired intervention")
    for row in rows:
        group = groups[row["policy"], row["variant"]]
        verify_choice(model, group, row)
        row["ticks"] = {arm: run["ticks"] for arm, run in group.items()}
        name = f"{prefix}-{row['policy']}-{row['variant']}"
        record = read(folder / (name + ".json"))["record"]
        row["profile"] = profile(record, name)
        row["cohort"] = prefix
        row["caseId"] = name
        if not row["step"]:
            continue
        events = {o["startStep"]: o for o in record["opportunities"]}
        selected = events.get(row["step"])
        if (not selected or selected["response"] != row["response"] or
                selected["status"] != group["original"]["status"] or
                any(step not in events or events[step]["endStep"] > row["step"] or
                    events[step]["status"] != "Eligible" for step in row["evidence"])):
            raise ValueError(f"Evidence mismatch: {name}")
        row["before"] = group["original"]["before"]
    return rows


def failure(row, horizon, arm):
    scores = row[f"net{horizon}"]
    if not row["step"]:
        return None
    best = max(("original", "thrust", "delayed"), key=scores.get)
    gain = scores[arm] - scores["original"]
    missed = scores[best] - scores[arm]
    if missed <= 0:
        return None
    kind = "loss" if gain < 0 else "kept" if row["moves"][arm] == row["original"] else "smaller"
    return dict(caseId=row["caseId"], horizon=horizon, arm=arm, gain=gain, gap=missed, best=best,
                kind=kind, prediction=row["label"], step=row["step"], evidence=row["evidence"])


def summarize(rows, horizon):
    out = {}
    for arm in ("prediction", "value", "thrust", "delayed"):
        by_seed = defaultdict(list)
        diff = []
        for row in rows:
            score = row[f"net{horizon}"]
            diff.append(score[arm] - score["original"])
            by_seed[row["variant"]].append(score[arm] - score["thrust"])
        out[arm] = dict(gain=sum(diff), wins=sum(x > 0 for x in diff), losses=sum(x < 0 for x in diff),
                        changed=sum(bool(r["step"] and r["moves"][arm] != r["original"]) for r in rows),
                        vsThrust=interval([statistics.mean(g) for g in by_seed.values()]))
    return out


def compare_without_forecast(history, rows):
    # Same trigger and observations. Only the forecast label used to rank moves is removed.
    pooled = estimate([dict(r, forecast="any") for r in history])
    active = [r for r in rows if r["step"]]
    differing = []
    for row in active:
        pick = choose(pooled, row["original"], "any")
        if row["moves"][pick] != row["moves"]["value"]:
            differing.append(row["caseId"])
    return dict(model=pooled, active=len(active), differing=differing)


def review(root, folder):
    model = read(folder / "frozen.json")
    history = historical(root)
    if model != estimate(history):
        raise ValueError("Frozen model differs from training output")
    rows = audit(folder, model, False) + audit(folder, model, True)
    if len({row["profile"]["matchId"] for row in rows}) != len(rows):
        raise ValueError("Repeated profile ID")
    reports = {}
    for cohort in ("all", "counter", "passive"):
        group = [r for r in rows if cohort == "all" or cohort == r["cohort"]]
        reports[cohort] = {str(n): summarize(group, n) for n in (60, 120)}
    cases = [c for row in rows for n in (60, 120) for arm in ("value", "prediction")
             if (c := failure(row, n, arm))]
    cases.sort(key=lambda c: (c["gain"], -c["gap"], c["caseId"]))
    return dict(model=model, rows=rows, reports=reports, cases=cases,
                withoutForecast=compare_without_forecast(history, rows))


def build(data):
    template = Path(__file__).with_suffix(".html").read_text(encoding="utf-8")
    body = json.dumps(data, ensure_ascii=False, allow_nan=False, separators=(",", ":"))
    return template.replace("/*REPORT*/null", body.replace("<", "\\u003c"))


def write(path, value):
    with path.open("x", encoding="utf-8") as file:
        json.dump(value, file, ensure_ascii=False, indent=2)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("history", type=Path)
    command = parser.add_mutually_exclusive_group(required=True)
    command.add_argument("--freeze", type=Path)
    command.add_argument("--review", type=Path)
    parser.add_argument("--html", type=Path)
    parser.add_argument("--json", type=Path)
    args = parser.parse_args()
    if args.freeze:
        write(args.freeze, estimate(historical(args.history)))
    else:
        if not args.html or not args.json:
            parser.error("Provide --html and --json for a review")
        result = review(args.history, args.review)
        page = build(result)
        write(args.json, result)
        with args.html.open("x", encoding="utf-8") as pagefile:
            pagefile.write(page)
