"""Audit a local 1v1 round. Counts actual starts, not buffered keys or requests."""
import argparse
import csv
import json
from collections import Counter
from pathlib import Path


DEFENDING = frozenset(("Guard", "Parry", "Mikiri", "Dodge"))
CONTACT = frozenset(("Hit", "Guarded", "Dodged", "Parried", "Mikiri", "Miss"))
UNRESOLVED = frozenset(("Open", "Ended", "Interrupted"))


def check(condition, message):
    if not condition:
        raise ValueError(message)


def forecast_audit(record):
    """Only strictly earlier decisions count as advance commitments."""
    forecasts = record.get("predictions") or []
    by_actual = {}
    for event in forecasts:
        commit = event["committed"]
        examples = [event["second"], event["third"]]
        if event.get("trigger", "interval") == "interval":
            examples.insert(0, event["first"])
        check(0 < examples[0] and examples == sorted(set(examples)) and examples[-1] < commit,
              f"Forecast at {commit} used an incomplete or future sample")
        actual = event["actual"]
        if event["applied"]:
            check(event["applied"] >= commit, f"Forecast applied before commitment at {commit}")
        if not actual:
            continue  # A bait can expire without a matching player action.
        check(actual >= commit, f"Retrospective prediction at {commit} for {actual}")
        check(actual not in by_actual, f"Duplicate prediction of start {actual}")
        if event["contact"]:
            check(event["contact"] >= actual, f"Contact before start {actual}")
        by_actual[actual] = event
    return by_actual


def defense_label(row, prediction):
    if row["before"] in DEFENDING and row["defense"] == row["start"]:
        if prediction and prediction["committed"] < row["start"] and 0 < prediction["applied"] <= row["start"]:
            return "predicted_and_held"
        return "already_defending"
    if not row["defense"]:
        return "no_defense"
    if prediction and prediction["applied"] == row["defense"]:
        return "predicted" if prediction["committed"] < row["start"] else "same_tick_plan"
    if row["defense"] == row["start"]:
        return "simultaneous"
    if row.get("defenseSource") == "mirror_guard" and row["defenseConfirmed"] < row["start"]:
        return "copied_previous_guard"
    if row["recognized"] and row["defense"] >= row["recognized"]:
        return "after_recognition"
    # An unrelated spacing decision can coincide with the attack. Don't automatically
    # clear it just because a source label exists: replay the same prefix without the tap.
    return "check_early_defense"


def check_cue(row, duration):
    """Validate evidence timestamps. Older traces without source fields remain readable."""
    source, at = row.get("defenseSource"), row["defense"]
    if not source:
        return
    seen, confirmed = row.get("defenseEvidence", 0), row.get("defenseConfirmed", 0)
    check(at > 0 and 0 <= seen <= at and 0 <= confirmed <= at, f"Broken defense cue at {at}")
    if source == "mirror_guard":
        check(row.get("response") == "Guard" and 0 < seen <= confirmed < at and
              (confirmed - seen + 1) * duration >= .1799, f"Guard copy without sustained pose at {at}")
    if source == "recognized":
        check(seen == row["start"] and 0 < row["recognized"] <= row["threat"] <= at == confirmed,
              f"Defense without a recognized threat at {at}")


def starts(record):
    moves = record.get("opponentBehaviors", [])
    return {(r["step"], r["clip"], r.get("planId", 0)) for r in moves
            if r.get("segment", 0) > 0 and r.get("clip") and r.get("branchState", "") in ("", "started")}


def audit(record):
    check("launches" in record, "Requires an export with per-action launch records")
    for key in ("droppedLaunches", "droppedStrikes", "droppedOpponentBehaviors", "droppedPredictions"):
        check(record.get(key) == 0, f"Missing or truncated evidence ({key})")
    duration = record["fixedStepSeconds"]
    check(0 < duration <= .1, "Invalid timestep")
    observed = forecast_audit(record)
    rows = []
    contacts = {(s["step"], s["clip"], s["result"]): s for s in record["strikes"]
                if s["attacker"] == "Player" and s.get("space") == "GroundLaunch"}
    received = {s["step"] for s in record["strikes"] if s["attacker"] == "Demon" and s["result"] == "Hit"}
    previous, versions = -1, set()
    for attempt in record["launches"]:
        start, end, version = attempt["start"], attempt["end"], attempt["version"]
        result, clip = attempt["result"], attempt["clip"]
        check(start > previous and version not in versions, f"Duplicate or unordered start {start}")
        previous = start
        versions.add(version)
        check(result in CONTACT | UNRESOLVED, f"Unknown result {result}")
        check(start <= record["step"] and ((result == "Open" and end == 0)
              or (result != "Open" and start <= end <= record["step"])), f"Broken timing at {start}")
        if result in CONTACT:
            check((end, clip, result) in contacts, f"No matching strike at {end}")
        for field in ("recognized", "threat", "defense"):
            t = attempt[field]
            check(not t or start <= t <= (end or record["step"]), f"{field} outside action at {start}")
        check(not attempt["threat"] or 0 < attempt["recognized"] <= attempt["threat"],
              f"Threat before recognition at {start}")
        if attempt["recognized"]:
            check((attempt["recognized"]-start) * duration * 1000 + .51 >= attempt["readMs"] >= 155,
                  f"Unaccounted instant read at {start}")
        lift, ko = attempt["lifted"], attempt["knockout"]
        check(not (ko and lift) and (result == "Hit" or not (ko or lift)), f"Invalid lift at {start}")
        if "traded" in attempt:
            check(attempt["traded"] == (result == "Hit" and end in received),
                  f"Trade not supported by both contacts at {end}")
        if attempt.get("followable"):
            check(lift and not attempt.get("traded"), f"Impossible linked lift at {end}")
        check_cue(attempt, duration)
        prediction = observed.get(start)
        row = dict(attempt)
        row["commit"] = prediction["committed"] if prediction else 0
        row["applied"] = prediction["applied"] if prediction else 0
        row["timing"] = defense_label(row, prediction)
        for field in ("end", "commit", "applied", "defense", "recognized"):
            row[field + "OffsetMs"] = round((row[field]-start)*duration*1000) if row[field] else None
        rows.append(row)
    complete = record.get("droppedModelEvents") == 0
    events = record.get("llm") or []
    moves = starts(record)
    counters = Counter(r["result"] for r in rows)
    summary = dict(starts=len(rows), results=dict(sorted(counters.items())),
                   lifts=sum(r["lifted"] for r in rows), knockouts=sum(r["knockout"] for r in rows),
                   defense_timing=dict(Counter(r["timing"] for r in rows)),
                   predictions=dict(Counter(r["outcome"] for r in record.get("predictions") or [])),
                   model_requests=sum(e["kind"] == "request" for e in events) if complete else None,
                   model_selections=sum(e["kind"] == "selected" for e in events) if complete else None,
                   model_activations=sum(e["kind"] == "strategy_applied" for e in events) if complete else None,
                   model_attack_starts=sum(plan > 0 for step, clip, plan in moves))
    if rows and all("traded" in r and "followable" in r for r in rows):
        summary.update(trades=sum(r["traded"] for r in rows), linked_lifts=sum(r["followable"] for r in rows))
    return summary, rows


def review(source, out=None):
    record = json.loads(Path(source).read_text(encoding="utf-8-sig"))
    summary, rows = audit(record)
    if out:
        path = Path(out)
        check(path.resolve() != Path(source).resolve(), "Choose a separate output path")
        with path.open("w", encoding="utf-8-sig", newline="") as stream:
            writer = csv.DictWriter(stream, fieldnames=list(rows[0]) if rows else ["start", "end", "result"])
            writer.writeheader()
            writer.writerows(rows)
    return summary


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("round", type=Path)
    parser.add_argument("--csv", type=Path)
    args = parser.parse_args()
    print(json.dumps(review(args.round, args.csv), ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()

