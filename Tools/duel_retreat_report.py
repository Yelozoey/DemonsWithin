"""Score forecasts at the visible tell. Each file is an isolated round, never a shared history."""
import argparse
from collections import Counter
import json
from pathlib import Path

from duel_response_replay import replay


def score(record):
    if not record.get("validationRun") or record.get("fixedStepSeconds", 0) <= 0 or record.get("droppedOpportunities"):
        raise ValueError("Expected an untruncated validation round")
    events = record["opportunities"]
    strict = list(replay(record, strategy="strict"))
    actual = list(replay(record))
    transfer = any("sharedRetreatSteps" in event for event in events)
    previous = list(replay(record, strategy="beforeReset"))
    current = any("inactiveReset" in event for event in events)
    expected = list(replay(record, strategy="transfer")) if current else (previous if transfer else strict)
    eligible = [e for e in events if e["status"] == "Eligible"]
    if not len(actual) == len(strict) == len(eligible) == record["eligibleOpportunities"]:
        raise ValueError("Incomplete opportunity history")
    counts = Counter(eligible=0, retreats=0, noHistory=0, strictHits=0, strictFalse=0,
                     hits=0, false=0, missed=0, tentativeHits=0, tentativeFalse=0)
    trace = []
    for event, base, row, check, prior in zip(eligible, strict, actual, expected, previous, strict=True):
        start = event["startStep"]
        if row["origin"] != "recorded" or start != row["startStep"] or start != base["startStep"]:
            raise ValueError("Missing or misordered predictions")
        predicted = row["prediction"]
        for key in ("state", "response", "samples", "basis", "evidence"):
            if (predicted.get(key) or "") != (check["prediction"].get(key) or ""):
                raise ValueError(f"Runtime differs from replay at {start}: {key}")
        old = base["prediction"]
        retreat = row["actual"] == "Retreat"
        hit = predicted.get("response") == "Retreat" and predicted["state"] == "ready"
        original = old.get("response") == "Retreat"
        previous_hit = prior["prediction"].get("response") == "Retreat" and prior["prediction"]["state"] == "ready"
        tentative = predicted.get("state") == "tentative" and predicted.get("response") == "Retreat"
        counts.update(eligible=1, retreats=int(retreat), noHistory=int(retreat and not row["history"]),
                      priorHits=int(previous_hit and retreat), priorFalse=int(previous_hit and not retreat),
                      inactiveResets=int(event.get("inactiveReset", False)),
                      strictHits=int(original and retreat), strictFalse=int(original and not retreat),
                      hits=int(hit and retreat), false=int(hit and not retreat), missed=int(not hit and retreat),
                      tentativeHits=int(tentative and retreat), tentativeFalse=int(tentative and not retreat))
        trace.append({"step": start, "clip": row["clip"], "range": row["range"],
                      "windup": event.get("windupSeconds"), "strict": old, "forecast": predicted,
                      "actual": row["actual"], "radialAfter": event.get("radialMetres"),
                      "inactiveReset": event.get("inactiveReset", False), "priorReady": previous_hit})
    return counts, trace


def report(folder):
    totals, rounds = {}, {}
    for path in sorted(folder.glob("*.json")):
        record = json.loads(path.read_text(encoding="utf-8-sig"))
        counts, trace = score(record)
        group = path.stem.rsplit("-", 1)[0]
        totals.setdefault(group, Counter()).update(counts)
        rounds[path.stem] = {"counts": counts, "trace": trace}
    if not rounds:
        raise ValueError("No round logs in folder")
    return {"totals": totals, "rounds": rounds}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--include", type=Path, action="append", default=[],
                        help="Additional round folder. Prefix each group with its folder name.")
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--html", type=Path, help="New standalone interactive report")
    args = parser.parse_args()
    if args.include:
        result = {"totals": {}, "rounds": {}}
        folders = [args.folder, *args.include]
        if len({f.name for f in folders}) != len(folders):
            parser.error("Folder names must be unique")
        for folder in folders:
            batch = report(folder)
            for section in result:
                result[section].update({folder.name + "-" + key: value for key, value in batch[section].items()})
    else:
        result = report(args.folder)
    with args.out.open("x", encoding="utf8") as output:
        json.dump(result, output, ensure_ascii=False, indent=2)
    if args.html:
        page = Path(__file__).with_name("duel_retreat_view.html").read_text(encoding="utf8")
        data = json.dumps(result, ensure_ascii=False, separators=(",", ":")).replace("<", "\\u003c")
        with args.html.open("x", encoding="utf8") as output:
            output.write(page.replace("/*REPORT*/null", data))
    print(json.dumps(result["totals"]))
