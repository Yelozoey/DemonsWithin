"""Build an offline, shareable decision timeline from one DuelExperiment directory."""
import argparse
from collections import Counter
import json
from pathlib import Path

from duel_response_replay import metrics, replay


def continuous(folder):
    summary = {}
    for mode in ("fixed", "adaptive"):
        counts = Counter()
        pooled = Counter()
        results = []
        for path in sorted(folder.glob(mode + "-*.json")):
            record = json.loads(path.read_text(encoding="utf-8-sig"))
            if not record["validationRun"] or record["droppedOpportunities"] or record["fixedStepSeconds"] <= 0:
                raise ValueError(f"Invalid or incomplete validation log: {path}")
            examples = list(replay(record))
            strategy = "strict"
            if any("sharedRetreatSteps" in event for event in record["opportunities"]):
                strategy = "transfer" if any("inactiveReset" in event for event in record["opportunities"]) else "beforeReset"
            recalculated = list(replay(record, strategy=strategy))
            for actual, expected in zip(examples, recalculated, strict=True):
                fields = ("state", "samples", "response", "basis", "evidence")
                if actual["origin"] != "recorded" or any(
                        (actual["prediction"].get(key) or "") != (expected["prediction"].get(key) or "")
                        for key in fields):
                    raise ValueError(f"Prediction mismatch: {path} step {actual['startStep']}")
            # Offline ablation only. Remove the clip key and the stored decision,
            # retaining all other grouping, timing, eligibility and label information.
            shared = list(replay({**record, "opportunities": [
                {**event, "clip": None} for event in record["opportunities"]]}, strategy="strict"))
            if [e["startStep"] for e in examples] != [e["startStep"] for e in shared]:
                raise ValueError("The comparison changed the decision opportunities")
            pooled.update({**metrics(shared),
                           "retreatPredictions": sum(e["prediction"].get("response") == "Retreat" for e in shared)})
            baseline = list(replay(record, strategy="strict"))
            row = {**metrics(examples), "retreats": sum(e["actual"] == "Retreat" for e in examples),
                   "retreatsWithoutHistory": sum(e["actual"] == "Retreat" and not e["history"] for e in examples),
                   "retreatPredictions": sum(e["prediction"]["state"] == "ready" and
                                             e["prediction"].get("response") == "Retreat" for e in examples),
                   "tentative": sum(e["prediction"]["state"] == "tentative" for e in examples)}
            counts.update(row)
            changes = [{"step": old["startStep"], "strict": old["prediction"].get("response"),
                        "pooled": new["prediction"].get("response"), "actual": old["actual"]}
                       for old, new in zip(baseline, shared, strict=True)
                       if (old["prediction"].get("response") or "") != (new["prediction"].get("response") or "")]
            results.append({"delayTicks": int(path.stem.split("-")[-1]), "steps": record["step"],
                            "changedPredictions": changes, **row})
        summary[mode] = {"totals": dict(counts), "ignoreClipOffline": dict(pooled), "rounds": results}
    if any([r["delayTicks"] for r in group["rounds"]] != list(range(1, 7)) for group in summary.values()):
        raise ValueError("Unpaired or missing continuous rounds")
    return summary


def make_view(folder):
    def load(name):
        return json.loads((folder / (name + ".json")).read_text(encoding="utf-8-sig"))

    log = load("switch")
    # The first schema 2 fixtures used the manual export path without a validation flag.
    if log["rulesVersion"] != "controlled" or log["modeAtExport"] != "LLM":
        raise ValueError("Use an editor fixture export")
    window = load("window-Retreat")
    comparison = load("branches")
    tape = load("replay")
    if comparison["before"] != tape["frames"][comparison["prefixTicks"] - 1]:
        raise ValueError("Mismatched replay and fork")
    if [b["choice"] for b in comparison["branches"]] != ["Slide", "Chase", "None"]:
        raise ValueError("Missing decision alternatives")
    lengths = {len(b["frames"]) for b in comparison["branches"]}
    if len(lengths) != 1 or not min(lengths):
        raise ValueError("Unaligned results")
    selected = next(e for e in log["llm"] if e["kind"] == "selected")
    if not any(g["goal"] == selected["goal"] and g["evidence"] == selected["evidence"]
               and set(selected["branches"]) <= set(g["branches"]) for g in window["goals"]):
        raise ValueError("Candidate and accepted reply disagree")
    data = {"choices": window["goals"], "selected": selected, "actions": log["opportunities"],
            "events": [{key: event.get(key) for key in ("kind", "step", "evidence", "reason")}
                       for event in log["llm"]], "trial": comparison, "delta": tape["delta"]}
    template = Path(__file__).with_name("duel_replay_view.html").read_text(encoding="utf8")
    encoded = json.dumps(data, ensure_ascii=False, separators=(",", ":")).replace("<", "\\u003c")
    return template.replace("/*DATA*/null", encoded)


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("folder", type=Path)
    args = cli.parse_args()
    if (args.folder / "continuous").exists():
        results = continuous(args.folder / "continuous")
        (args.folder / "continuous.json").write_text(json.dumps(results, indent=2), encoding="utf8")
    (args.folder / "replay.html").write_text(make_view(args.folder), encoding="utf8")
