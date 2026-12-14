"""Summarize WebGL script trials, preserving the link from each action to its evidence."""

import argparse
from collections import Counter
import json
from pathlib import Path
from statistics import median

from duel_response_replay import metrics, replay


def compare_choices(events):
    """Evaluate the ordered-candidate baseline only at an observed reply step."""
    requests = {e["requestId"]: e for e in events if e["kind"] == "request"}
    pairs = []
    for choice in events:
        if choice["kind"] != "selected":
            continue
        request = requests.get(choice["requestId"])
        if not request or not request.get("contextJson"):
            continue
        offers = json.loads(request["contextJson"])["goals"]
        candidates = {offer["goal"]: offer["branches"] for offer in offers}
        goal, branches = choice["goal"], choice["branches"]
        if (goal not in candidates or not 2 <= len(branches) <= 4 or
                len(set(branches)) != len(branches) or not set(branches) <= set(candidates[goal]) or
                request["step"] > choice["step"] or request["window"] != choice["window"]):
            raise ValueError(f"Inconsistent choice for request {choice['requestId']}")
        first = offers[0]
        pairs.append({
            "requestId": choice["requestId"], "window": choice["window"],
            "requestStep": request["step"], "replyStep": choice["step"],
            "candidates": candidates,
            "ruleGoal": first["goal"], "ruleBranches": first["branches"][:2],
            "modelGoal": goal, "modelBranches": branches,
            "sameGoal": goal == first["goal"],
            "sameFirst": (goal, branches[0]) == (first["goal"], first["branches"][0]),
        })
    return pairs


def analyze(trial):
    record = trial["record"]
    mode = record["modeAtExport"]
    if not record["validationRun"] or mode != trial["mode"]:
        raise ValueError("Expected a QA record with matching mode")
    events = record["llm"]
    selected = {e["requestId"]: e for e in events if e["kind"] == "selected"}
    rejected = [e for e in events if e["kind"] == "rejected"]
    examples = list(replay(record))
    opportunities = record["opportunities"]
    actions = []
    for action in record["opponentBehaviors"]:
        if action["move"] not in ("chase", "slide") or action.get("branchState") == "selected":
            continue
        plan_id = action["planId"]
        plan = selected.get(plan_id)
        actions.append({
            "step": action["step"], "move": action["move"], "source": action["source"],
            "planId": plan_id, "parentPlanId": action.get("parentPlanId", 0),
            "goal": plan["goal"] if plan else None,
            "evidence": plan.get("evidence") if plan else None,
        })

    latencies = [event["latencyMs"] for event in selected.values()]
    counts = metrics(examples)
    inputs = [item for item in record["input"] if item["phase"] == "Performed"]
    guard_step = next((item["step"] for item in inputs if item["action"] == "Guard"), None)
    counter_step = next((item["step"] for item in inputs if item["action"] == "Quick"
                         and guard_step is not None and item["step"] > guard_step), None)
    pursued = [e for e in selected.values() if e["goal"] == "pursue"]
    pairs = compare_choices(events)
    counts.update({
        "pairedChoices": len(pairs),
        "sameGoal": sum(pair["sameGoal"] for pair in pairs),
        "sameFirst": sum(pair["sameFirst"] for pair in pairs),
        "retreats": sum(row["actual"] == "Retreat" for row in examples),
        "requests": sum(e["kind"] == "request" for e in events),
        "selected": len(selected),
        "applied": len({e["requestId"] for e in events if e["kind"] == "strategy_applied"}),
        "rejected": len(rejected),
        "timeouts": sum(e["reason"] == "Timeout" for e in rejected),
        "planAttackStarts": sum(e["planId"] > 0 for e in opportunities),
        "localSlides": sum(a["move"] == "slide" and a["source"] == "Local" for a in actions),
        "modelSlides": sum(a["move"] == "slide" and a["source"] == "LLM" for a in actions),
        "pursueWithEvidence": sum(bool(e.get("evidence")) for e in pursued),
        "pursueWithoutEvidence": sum(not e.get("evidence") for e in pursued),
    })
    return {
        "matchId": record["matchId"], "mode": mode, "style": trial["style"], "repeat": trial["repeat"],
        "rules": record["rulesVersion"], "build": trial["build"], "outcome": record["outcome"],
        "exitReason": record.get("exitReason"), "step": record["step"],
        "combatSeconds": round(record["step"] * record["fixedStepSeconds"], 3),
        "elapsedMs": trial["elapsedMs"], "switchMs": trial["switchMs"],
        "guardInputStep": guard_step, "counterInputStep": counter_step,
        "truncated": any(value for key, value in record.items() if key.startswith("dropped")),
        "selectedLatencyMedianMs": median(latencies) if latencies else None,
        "counts": counts,
        "excluded": Counter(e["status"] for e in opportunities if e["status"] != "Eligible"),
        "reasons": Counter(e["reason"] for e in rejected),
        "movement": actions, "responses": examples, "choicePairs": pairs,
    }


def summarize(lines):
    rows = []
    seen = set()
    totals = Counter()
    configuration = None
    for line in lines:
        if not line.strip():
            continue
        row = analyze(json.loads(line))
        key = (row["build"], row["rules"])
        if configuration is not None and configuration != key:
            raise ValueError("Different builds or rules must be reported separately")
        configuration = key
        if row["matchId"] in seen:
            raise ValueError("Duplicate match " + row["matchId"])
        seen.add(row["matchId"])
        rows.append(row)
        if not row["truncated"]:
            totals.update(row["counts"])
    if not rows:
        raise ValueError("Empty batch")
    return {
        "trials": len(rows),
        "outcomes": Counter(row["outcome"] for row in rows),
        "excludedTruncated": sum(row["truncated"] for row in rows),
        "totals": totals, "rounds": rows,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("batch", type=Path, help="batch.jsonl from Tools/Web/duel_batch.cjs")
    parser.add_argument("--out", type=Path, help="New file for per-match results and decision traces")
    args = parser.parse_args()
    with args.batch.open(encoding="utf-8") as stream:
        report = summarize(stream)
    if args.out:
        with args.out.open("x", encoding="utf-8") as stream:
            json.dump(report, stream, indent=2, ensure_ascii=False)
    print(json.dumps({key: value for key, value in report.items() if key != "rounds"}, indent=2))


if __name__ == "__main__":
    main()
