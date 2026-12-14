"""Build a local investigation page from matched Unity traces and whole-round exports."""
import argparse
from collections import Counter
import json
from pathlib import Path

from duel_inspector import prepare
from duel_response_replay import RESPONSES, replay

FAMILIES = ("retreat", "switch", "alternating", "stop")
SEQUENCES = ("alternating", "reverse", "random", "flip")
COHORTS = {
    "sweep": (range(4, 16), FAMILIES), "audit": (range(16, 32), FAMILIES),
    "sequences": (range(32, 48), SEQUENCES),
    "unseen": (range(144, 160), (*FAMILIES, "reverse", "random", "flip")),
    "guard-check": (range(160, 176), (*FAMILIES, "reverse", "random", "flip")),
}


def collect(root, fresh=None, guard=None):
    result, ids, seeds = [], set(), set()
    for group, (variants, policies) in COHORTS.items():
        location = {"unseen": fresh, "guard-check": guard}.get(group, root)
        if location is None:
            continue
        folder = location / group
        if seeds.intersection(variants):
            raise ValueError("Overlapping opening seeds")
        seeds.update(variants)
        for variant in variants:
            for policy in policies:
                for mode in ("fixed", "adaptive"):
                    name = f"{mode}-{policy}-{variant}"
                    log = read(folder / (name + ".json"))
                    uid = log["matchId"]
                    if (not uid or uid in ids or not log["validationRun"] or log["droppedOpportunities"]
                            or not 0 < log["fixedStepSeconds"] < 1
                            or (log["modeAtExport"] == "Adaptive") != (mode == "adaptive")):
                        raise ValueError(f"Duplicate, incomplete or mismatched round: {group}/{name}")
                    ids.add(uid)
                    prev = -1
                    for event in log["opportunities"]:
                        if (not prev <= event["startStep"] <= event["endStep"] <= log["step"]
                                or event["response"] not in RESPONSES
                                or event["distance"] not in ("Near", "Mid", "Far")):
                            raise ValueError(f"Invalid opportunity in {name}")
                        prev = event["endStep"]
                    result.append((dict(group=group, mode=mode, policy=policy, variant=variant, name=name,
                                        match=uid, delta=log["fixedStepSeconds"]), log))
    return result


def heat_records(logs):
    fields = ("status", "startStep", "endStep", "responseStep", "distance", "startMetres",
              "opener", "clip", "response", "result", "windupSeconds", "startPlayerPhase")
    return [{**meta, "events": [{k: event.get(k) for k in fields} for event in log["opportunities"]]}
            for meta, log in logs]


GRID = [(minimum, seconds) for minimum in (1, 2, 3) for seconds in range(4, 25, 4)]
DEFAULT = (2, 24)


def score(log, settings, *, audit=False, guard_seconds=0):
    result = Counter(tp=0, fp=0, fn=0, tn=0)
    minimum, seconds = settings
    for item in replay(log, strategy="transfer", minimum=minimum, seconds=seconds, guard_seconds=guard_seconds):
        p = item["prediction"]
        if audit:
            event = audit[item["startStep"]]
            stored = event["prediction"]
            if (p["state"] != stored["state"] or (p.get("response") or "") != (stored.get("response") or "")
                    or (p.get("evidence") or []) != (event.get("sharedRetreatSteps") or [])):
                raise ValueError(f"Baseline mismatch at {item['startStep']}")
        actual = item["actual"] == "Retreat"
        predicted = p["state"] == "ready" and p.get("response") == "Retreat"
        result["tp" if actual and predicted else "fn" if actual else "fp" if predicted else "tn"] += 1
    return result


def f1(c):
    tp = c["tp"]
    return 2 * tp / max(1, 2 * tp + c["fn"] + c["fp"])


def totals(items, settings):
    out = Counter(tp=0, fp=0, fn=0, tn=0)
    for _, log in items:
        out.update(score(log, settings))
    return out


def freeze(items):
    training = [(m, log) for m, log in items if m["group"] == "sweep"]
    if not training:
        raise ValueError("No screening rounds")
    grid = {setting: totals(training, setting) for setting in GRID}
    # Ties prefer fewer false alarms, then more evidence and shorter history.
    best = max(GRID, key=lambda x: (f1(grid[x]), -grid[x]["fp"], x[0], -x[1]))
    return {"selected": list(best), "reference": list(DEFAULT),
            "training": [{"params": list(k), **v} for k, v in grid.items()]}


def evaluate(logs, locked):
    if freeze(logs) != locked:
        raise ValueError("Screening data changed after selection")
    selected = tuple(locked["selected"])
    reports = {}
    for meta, log in logs:
        events = {e["startStep"]: e for e in log["opportunities"] if e["status"] == "Eligible"}
        baseline = score(log, DEFAULT, audit=events)
        if sum(baseline.values()) != len(events):
            raise ValueError("Mismatched denominators")
        chosen = score(log, selected)
        guarded = score(log, (1, 24), guard_seconds=24) if meta["group"] == "guard-check" else None
        group = reports.setdefault(meta["group"], {})
        for key in ("all", meta["policy"], meta["mode"]):
            entry = group.setdefault(key, {"reference": Counter(), "selected": Counter(), "rounds": 0})
            entry["reference"].update(baseline)
            entry["selected"].update(chosen)
            if guarded is not None:
                entry.setdefault("guarded", Counter()).update(guarded)
            entry["rounds"] += 1
    return {**locked, "reports": reports}


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def paired(folder):
    cases = []
    for path in sorted(folder.glob("*-fixed.trace")):
        key = path.stem.removesuffix("-fixed")
        def load(mode):
            trace = read(folder / f"{key}-{mode}.trace")
            if not trace["record"].get("validationRun"):
                raise ValueError("Use paired experiment traces")
            return prepare(trace, mode)
        a, repeat, b = map(load, ("fixed", "repeat", "adaptive"))
        if not a["frames"] or a["frames"] != repeat["frames"]:
            raise ValueError(f"Control replay diverged: {key}")
        cases.append(dict(key=key, a=a, b=b))
    if not cases:
        raise ValueError("No paired traces")
    return cases


def build(data):
    payload = json.dumps(data, allow_nan=False, ensure_ascii=False, separators=(",", ":"))
    return Path(__file__).with_suffix(".html").read_text(encoding="utf-8").replace(
        "/*LAB*/null", payload.replace("<", "\\u003c"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pairs", type=Path, help="Folder produced by DEMONS_TRACE_SUITE=3")
    parser.add_argument("--history", type=Path, required=True, help="Folder containing sweep, audit and sequences")
    parser.add_argument("--guard", type=Path, help="Folder produced by DEMONS_TRACE_SUITE=4")
    parser.add_argument("--report", type=Path, help="Save the offline scores separately")
    parser.add_argument("--out", required=True, type=Path)
    args = parser.parse_args()
    locked = freeze([(dict(group="sweep"), read(p)) for p in (args.history / "sweep").glob("*.json")])
    logs = collect(args.history, args.pairs, args.guard)
    data = dict(pairs=paired(args.pairs), rounds=heat_records(logs), results=evaluate(logs, locked))
    if args.report:
        with args.report.open("x", encoding="utf-8") as output:
            json.dump(data["results"], output, indent=2)
    rendered = build(data)
    with args.out.open("x", encoding="utf-8") as stream:
        stream.write(rendered)
    print(len(data["pairs"]), "verified pairs")
