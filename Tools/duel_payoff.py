"""Audit four matched editor runs per script, including rounds with no forecast."""
import argparse
from collections import defaultdict
import json
from pathlib import Path
import random

ARMS = ("original", "prediction", "thrust", "delayed")
PROFILES = ("alternating", "reverse", "flip", "random")
PREFIX = ("step", "tick", "tell", "forecast", "evidence", "before", "original", "thrust", "delayed")


def pair_runs(runs):
    groups = defaultdict(dict)
    for run in runs:
        key = run["policy"], run["variant"]
        arm = run["arm"]
        if arm in groups[key] or arm not in ARMS:
            raise ValueError(f"Duplicate or unknown arm {key} {arm}")
        groups[key][arm] = run
    for key, group in groups.items():
        if set(group) != set(ARMS):
            raise ValueError(f"Missing arm {key}")
        base, pred = group["original"], group["prediction"]
        active = base["step"] > 0
        evidence = base["evidence"] or []
        if active and (base["forecast"] not in ("Retreat", "Guard") or
                       not 3 <= len(evidence) <= 6 or sorted(set(evidence)) != evidence or
                       evidence[0] <= 0 or evidence[-1] >= base["step"] or
                       base["before"]["step"] != base["step"] or base["tick"] < 0):
            raise ValueError(f"Invalid pre-choice evidence {key}")
        outcomes = {}
        for arm, run in group.items():
            if any(run[field] != base[field] for field in PREFIX):
                raise ValueError(f"Different decisions {key}")
            if not active:
                if any(run[f] for f in ("net60", "net120", "ticks", "actual", "selected", "forecast", "evidence")):
                    raise ValueError(f"Unexpected intervention {key}")
                if any(run[k] != base[k] for k in ("finalPlayer", "finalDemon", "counterStarts", "counterInputs")):
                    raise ValueError(f"Divergent unchanged game {key}")
                continue
            pick = ("thrust" if base["forecast"] == "Retreat" else "delayed") if arm == "prediction" else arm
            if not run[pick] or run["selected"] != run[pick] or run["actual"] != run["selected"]:
                raise ValueError(f"Move did not execute {key} {arm}")
            if not 0 < run["ticks"] <= 120:
                raise ValueError(f"Invalid observation length {key} {arm}")
            taken = run["before"]["demon"]["health"] - run["finalDemon"]
            if (taken != run["damageTaken"] or
                    run["net120"] != run["before"]["player"]["health"] - run["finalPlayer"] - taken):
                raise ValueError(f"Inconsistent health {key}")
            result = tuple(run[k] for k in ("net60", "net120", "ticks", "status", "response",
                                            "finalPlayer", "finalDemon", "counterInputs", "counterStarts"))
            if outcomes.setdefault(run["actual"], result) != result:
                raise ValueError(f"Same move produced different outcomes {key}")
        # A different action can change the response. Judge correctness under the original opener.
        label = "skipped"
        if active:
            label = ("unknown" if base["status"] != "Eligible" else
                     "correct" if base["forecast"] == base["response"] else "incorrect")
        yield dict(policy=key[0], variant=key[1], step=base["step"], evidence=evidence,
                   forecast=base["forecast"], response=base["response"], label=label,
                   original=base["actual"], selected=pred["actual"], changed=active and base["actual"] != pred["actual"],
                   counterStarts=base["counterStarts"], taken={a: group[a]["damageTaken"] for a in ARMS},
                   **{f"net{n}": {arm: group[arm][f"net{n}"] for arm in ARMS} for n in (60, 120)})


def summarize(rows, horizon):
    values = [r[f"net{horizon}"] for r in rows]
    gains = [v["prediction"] - v["original"] for v in values]
    return dict(n=len(rows), active=sum(bool(r["step"]) for r in rows),
                changed=sum(r["changed"] for r in rows), better=sum(g > 0 for g in gains),
                worse=sum(g < 0 for g in gains), tied=gains.count(0),
                gain={a: sum(v[a] - v["original"] for v in values) for a in ARMS[1:]})


def intervals(rows):
    # Re-sample opening/delay variants, keeping all four response scripts together.
    blocks = defaultdict(list)
    for row in rows:
        blocks[row["variant"]].append(row["net120"])
    results = {}
    for arm in ("original", "thrust", "delayed"):
        rng = random.Random(1214)
        diffs = [sum(v["prediction"] - v[arm] for v in block) / len(block) for block in blocks.values()]
        means = sorted(sum(rng.choices(diffs, k=len(diffs))) / len(diffs) for _ in range(5000))
        results[arm] = [round(x, 3) for x in (sum(diffs) / len(diffs), means[125], means[4874])]
    return results


def same_frequency(rows, horizon):
    """Exact mean over all assignments preserving the thrust count within each script."""
    by_policy = {}
    for policy in PROFILES:
        active = [r for r in rows if r["step"] and r["policy"] == policy]
        n = len(active)
        k = sum(r["forecast"] == "Retreat" for r in active)
        gains = summarize(active, horizon)["gain"]
        expected = (k * gains["thrust"] + (n - k) * gains["delayed"]) / n if n else 0
        by_policy[policy] = dict(n=n, thrust=k, expected=expected, prediction=gains["prediction"],
                                 difference=gains["prediction"] - expected)
    return dict(byPolicy=by_policy,
                difference=sum(item["difference"] for item in by_policy.values()),
                informative=sum(item["n"] for item in by_policy.values() if 0 < item["thrust"] < item["n"]))


def attribute(row, horizon):
    if not row["step"]:
        return "skipped"
    net = row[f"net{horizon}"]
    gain = net["prediction"] - net["original"]
    if not row["changed"]:
        if gain:
            raise ValueError("Unchanged action cannot have a different score")
        return "unchanged"
    if row["label"] not in ("correct", "incorrect"):
        return "unscored"
    return row["label"] + ("Loss" if gain < 0 else "Win" if gain > 0 else "Tie")


def analyze(data):
    rows = list(pair_runs(data["runs"]))
    first = data.get("first", 80 if data["counter"] else 48)
    if (first, data["counter"], data.get("maxDelay", 10)) not in (
            (48, False, 10), (80, True, 10), (112, True, 14)):
        raise ValueError("Unknown scenario settings")
    if {(r["policy"], r["variant"]) for r in rows} != {(p, i) for p in PROFILES for i in range(first, first + 32)}:
        raise ValueError("Expected all 128 pre-specified scenarios")
    if data["delta"] <= 0 or not any(r["step"] for r in rows):
        raise ValueError("Missing timing or no legal decisions")
    starts = sum(r["counterStarts"] for r in rows)
    for row in rows:
        row["attribution"] = {str(n): attribute(row, n) for n in (60, 120)}
    if bool(starts) != data["counter"]:
        raise ValueError("Unexpected counter cohort")
    return dict(delta=data["delta"], first=first, maxDelay=data.get("maxDelay", 10),
                counter=data["counter"], counterStarts=starts,
                sameFrequency60=same_frequency(rows, 60), sameFrequency120=same_frequency(rows, 120),
                taken={a: sum(r["taken"][a] for r in rows) for a in ARMS},
                total60=summarize(rows, 60), total120=summarize(rows, 120),
                byPolicy={p: summarize([r for r in rows if r["policy"] == p], 120) for p in PROFILES},
                byLabel={k: summarize([r for r in rows if r["label"] == k], 120)
                         for k in ("correct", "incorrect", "unknown", "skipped")},
                vs120=intervals(rows), rows=rows)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", type=Path)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--counter", type=Path, help="Second raw cohort for the interactive report")
    parser.add_argument("--wide", type=Path, help="Optional wider-delay counter cohort")
    parser.add_argument("--html", type=Path)
    args = parser.parse_args()
    report = analyze(json.loads(args.input.read_text(encoding="utf-8-sig")))
    if args.html or args.counter or args.wide:
        if not args.html or not args.counter or report["counter"]:
            parser.error("Provide the passive input first and both --counter and --html")
        counter = analyze(json.loads(args.counter.read_text(encoding="utf-8-sig")))
        if counter["first"] != 80 or counter["delta"] != report["delta"]:
            parser.error("The second cohort must use counters and the same fixed timestep")
        reports = [report, counter]
        if args.wide:
            wide = analyze(json.loads(args.wide.read_text(encoding="utf-8-sig")))
            if wide["first"] != 112 or wide["delta"] != report["delta"]:
                parser.error("Expected the wider-delay cohort with matching fixed timestep")
            reports.append(wide)
        payload = json.dumps(reports, ensure_ascii=False, separators=(",", ":")).replace("<", "\\u003c")
        template = Path(__file__).with_name("duel_payoff.html").read_text(encoding="utf-8")
        with args.html.open("x", encoding="utf-8") as out:
            out.write(template.replace("/*DATA*/null", payload))
    with args.out.open("x", encoding="utf-8") as out:
        json.dump(report, out, ensure_ascii=False, indent=2)
    print(json.dumps({k: v for k, v in report.items() if k != "rows"}, indent=2))
