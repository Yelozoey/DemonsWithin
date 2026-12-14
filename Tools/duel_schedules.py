"""Full-round results for first forecast vs first legal opportunity after three visible tells."""
import argparse
from collections import defaultdict
import json
from pathlib import Path

from duel_payoff import PREFIX, PROFILES, analyze


def summarize(rows):
    report = {}
    for arm in ("thrust", "afterThree"):
        delta = [r[arm]["net"] - r["original"]["net"] for r in rows]
        report[arm] = dict(triggered=sum(r[arm]["step"] > 0 for r in rows),
                           changed=sum(r[arm]["changed"] for r in rows), gain=sum(delta),
                           better=sum(v > 0 for v in delta), worse=sum(v < 0 for v in delta))
    report["gap"] = report["thrust"]["gain"] - report["afterThree"]["gain"]
    return report


def compare(full, short):
    checked = analyze(short)
    if checked["first"] != 112 or any(full[k] != short[k] for k in ("first", "counter", "maxDelay", "delta")):
        raise ValueError("Require the same wider-delay cohort")
    reference = {(r["policy"], r["variant"], r["arm"]): r for r in short["runs"]}
    groups = defaultdict(dict)
    for run in full["runs"]:
        key = run["policy"], run["variant"]
        arm = run["arm"]
        if arm in groups[key] or arm not in ("original", "thrust", "afterThree"):
            raise ValueError("Duplicate or unknown arm")
        groups[key][arm] = run
    if set(groups) != {(p, v) for p in PROFILES for v in range(112, 144)}:
        raise ValueError("Missing scheduled rounds")
    rows = []
    for key, runs in groups.items():
        if len(runs) != 3:
            raise ValueError(f"Incomplete schedule {key}")
        row = dict(policy=key[0], variant=key[1])
        base = runs["original"]
        for arm, r in runs.items():
            if arm != "afterThree":
                ref = reference[(*key, arm)]
                if any(r[k] != ref[k] for k in (*PREFIX, "actual", "selected")):
                    raise ValueError(f"Schedule changed before intervention {key}")
                if r["tick"] + 120 <= 1500 and r["net120"] != ref["net120"]:
                    raise ValueError(f"Short-term score mismatch {key}")
            elif r["forecast"] or r["evidence"] or (r["step"] and r["tell"] < 4):
                raise ValueError("Simple schedule must ignore forecast")
            changed = r["actual"] != r["original"]
            if r["step"]:
                expected = r["original"] if arm == "original" else r["thrust"]
                if r["actual"] != expected or r["selected"] != expected or not 0 <= r["tick"] < 1500:
                    raise ValueError(f"Unexpected execution {key}")
            if not changed and any(r[k] != base[k] for k in ("finalPlayer", "finalDemon")):
                raise ValueError(f"Unchanged control diverged {key}")
            # Both arms share the same opening HP. The constant cancels in each paired difference.
            row[arm] = dict(step=r["step"], changed=changed, net=r["finalDemon"] - r["finalPlayer"])
        rows.append(row)
    return dict(total=summarize(rows),
                triggered=summarize([r for r in rows if r["thrust"]["step"]]),
                skipped=summarize([r for r in rows if not r["thrust"]["step"]]),
                byPolicy={p: summarize([r for r in rows if r["policy"] == p])
                                                 for p in PROFILES}, rows=rows)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    args = parser.parse_args()
    result = compare(*(json.loads((args.folder / file).read_text(encoding="utf-8-sig"))
                       for file in ("schedules.json", "counter.json")))
    with (args.folder / "schedule-review.json").open("x", encoding="utf-8") as f:
        json.dump(result, f, indent=2)
    print(result["total"], result["byPolicy"])
