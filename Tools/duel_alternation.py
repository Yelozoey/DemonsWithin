"""Replay a visible-tell alternation hypothesis without access to the input script."""
import argparse
from collections import Counter, defaultdict, deque
import json
from pathlib import Path


def decisions(record, *, check=False):
    if record.get("droppedOpportunities") or record["fixedStepSeconds"] <= 0:
        raise ValueError("An uninterrupted history and positive fixed step are required")
    delta = record["fixedStepSeconds"]
    history = deque(maxlen=6)
    last_end = -1
    for ordinal, event in enumerate(record["opportunities"], 1):
        start = event["startStep"]
        if start < last_end or event["endStep"] < start:
            raise ValueError("Overlapping or incomplete opportunities")
        last_end = event["endStep"]
        if check and event["tellIndex"] != ordinal:
            raise ValueError(f"Missing visible tell at {start}")
        # The sequence advances even during a stagger. It contributes no response label.
        if event["status"] != "Eligible":
            continue
        window = event.get("windupSeconds", 0)
        while history and (start - history[0][1]) * delta > 24.0001:
            history.popleft()
        outcome = ""
        proof = []
        if (len(history) >= 3 and event.get("startPlayerPhase") == "Ready" and window >= .1599
                and len({r[2] for r in history}) == 2):
            phase = history[-1][3]
            expected = "Retreat" if ordinal % 2 == phase else "Guard"
            fastest = min(ticks for _, _, response, _, ticks in history if response == expected)
            if (expected != "Retreat" or window >= .2399) and fastest * delta <= window + delta + .0001:
                outcome = expected
                proof = [r[0] for r in history]
        if check and (outcome != (event.get("sequenceForecast") or "") or
                      proof != (event.get("sequenceEvidence") or [])):
            raise ValueError(f"Forecast mismatch at tell {ordinal}, step {start}")
        response = event["response"]
        yield {"step": start, "tell": ordinal, "phase": event.get("startPlayerPhase"),
               "actual": response, "forecast": outcome, "evidence": proof, "window": window,
               "old": (event.get("prediction") or {}).get("response") if
               (event.get("prediction") or {}).get("state") == "ready" else ""}
        if event.get("startPlayerPhase") != "Ready":
            continue
        if response in ("Guard", "Retreat") and event["responseStep"] > start:
            phase = (ordinal + int(response == "Guard")) % 2
            if history and history[-1][3] != phase:
                history.clear()
            history.append((start, last_end, response, phase, event["responseStep"] - start))
        elif response != "Wait" or window >= .2399:
            history.clear()


def evaluate(folder, check):
    totals = defaultdict(Counter)
    rounds = {}
    for path in sorted(folder.glob("*.json")):
        record = json.loads(path.read_text(encoding="utf-8-sig"))
        if not record.get("validationRun"):
            raise ValueError("Expected editor validation logs")
        rows = list(decisions(record, check=check))
        if len(rows) != record["eligibleOpportunities"]:
            raise ValueError(f"Incomplete exchange log in {path.name}")
        rounds[path.stem] = rows
        counts = totals[path.stem.rsplit("-", 1)[0]]
        counts.update(rounds=1, eligible=len(rows))
        for row in rows:
            y, p = row["actual"], row["forecast"]
            counts.update(calls=int(bool(p)), correct=int(p == y), wrong=int(bool(p) and p != y),
                          retreats=int(y == "Retreat"), hits=int(y == p == "Retreat"),
                          false=int(p == "Retreat" and p != y),
                          oldHits=int(row["old"] == y == "Retreat"),
                          oldFalse=int(row["old"] == "Retreat" and y != "Retreat"))
    if not rounds:
        raise ValueError("No rounds found")
    return {"verifiedRuntime": check, "totals": totals, "rounds": rounds}


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("folder", type=Path)
    cli.add_argument("--out", type=Path, required=True)
    cli.add_argument("--html", type=Path, help="Standalone report for the editor sequences suite")
    cli.add_argument("--check", action="store_true", help="Require exact agreement with live sequence evidence")
    args = cli.parse_args()
    result = evaluate(args.folder, args.check)
    with args.out.open("x", encoding="utf8") as file:
        json.dump(result, file, indent=2, ensure_ascii=False)
    if args.html:
        template = Path(__file__).with_name("duel_alternation.html").read_text(encoding="utf8")
        data = json.dumps(result, ensure_ascii=False, separators=(",", ":")).replace("<", "\\u003c")
        with args.html.open("x", encoding="utf8") as file:
            file.write(template.replace("/*DATA*/null", data))
    for name, c in result["totals"].items():
        print(name, *(c[k] for k in ("rounds", "eligible", "calls", "correct", "wrong", "retreats", "hits", "false")))
