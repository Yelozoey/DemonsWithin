"""Compare observed slide starts with the Unity event log, never with proposed moves."""
import argparse
from collections import Counter
import json
from pathlib import Path
from statistics import median

BASE = ("still", "retreat", "guard", "alternating", "stop", "strafe", "escape")
SUITES = {
    "t01": (BASE, [1, *range(208, 224)], ("fixed", "adaptive", "pursuit")),
    "t02": (BASE + ("late", "burst"), range(224, 240), ("adaptive", "pursuit", "once", "habit")),
}


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def verify(row, record):
    moves = [m for m in record["opponentBehaviors"] if m["move"] == "slide" and m["clip"]]
    starts = row["slides"]
    expected = {"adaptive": {"Approach"}, "fixed": {"Approach"}, "pursuit": {"Retreat"},
                "once": {"Retreat"}, "habit": {"Retreat", "Habit"}}
    if (record["droppedOpponentBehaviors"] or record["droppedInput"] or record["droppedStrikes"]
            or not record["validationRun"] or record["step"] != row["steps"]
            or row["playerSlides"] or any(e["action"] == "Dodge" for e in record["input"])
            or any(m["source"] != "Local" or m["planId"] for m in moves)
            or starts != [m["step"] for m in moves] or starts != sorted(set(starts))
            or len(row["sources"]) != len(starts) or set(row["sources"]) - expected[row["arm"]]):
        raise ValueError("Inconsistent or incomplete slide evidence")
    if row["arm"] in ("once", "habit"):
        ids = row["eligible"]
        if len(ids) != len(starts) or sorted(set(ids)) != ids:
            raise ValueError("Repeated slide without an intervening eligible exchange")


def summarize(rows):
    return dict(matches=len(rows), slides=sum(len(r["slides"]) for r in rows),
                origins=dict(Counter(s for r in rows for s in r["sources"])),
                attacked=sum(bool(r["firstAttack"]) for r in rows),
                damagedPlayer=sum(bool(r["firstContact"]) for r in rows),
                net=sum(r["maxLeft"] - r["left"] - r["maxRight"] + r["right"] for r in rows),
                medianSlides=median(len(r["slides"]) for r in rows))


def audit(folder, suite):
    policies, variants, arms = SUITES[suite]
    expected = {(p, n, a) for p in policies for n in variants for a in arms}
    runs, ids, once = {}, set(), {}
    for path in folder.glob("*.sample"):
        row = read(path)
        policy, variant, arm = key = row["policy"], row["variant"], row["arm"]
        if key not in expected or key in runs or path.stem != f"{arm}-{policy}-{variant}":
            raise ValueError(f"Unexpected sample {path}")
        record = read(path.with_suffix(".json"))
        verify(row, record)
        match = record.pop("matchId")
        if not match or match in ids:
            raise ValueError("Duplicate or missing match id")
        ids.add(match)
        if arm in ("once", "habit"):
            once[key] = record
        if policy == "still" and variant == 1 and record["input"]:
            raise ValueError("Control has player inputs")
        runs[key] = row
    if runs.keys() != expected:
        raise ValueError("Incomplete paired cohort")
    report = {p: {a: summarize([r for (k, _, arm), r in runs.items() if arm == a and p in (k, "all")])
                  for a in arms} for p in ("all", *policies)}
    if suite == "t02":
        # Exclude only the unique match identifier. Compare all inputs, behaviors and results.
        report["historyChanged"] = [[p, n] for p in policies for n in variants
                                    if once[p, n, "once"] != once[p, n, "habit"] or
                                    any(v != runs[p, n, "habit"][k] for k, v in runs[p, n, "once"].items()
                                        if k != "arm")]
    else:
        report["noInput"] = [runs["still", 1, a] for a in arms]
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path, help="Experiment output containing slides/")
    parser.add_argument("--suite", choices=SUITES, required=True)
    args = parser.parse_args()
    print(json.dumps(audit(args.folder / "slides", args.suite), ensure_ascii=False, indent=2))
