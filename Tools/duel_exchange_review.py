"""Compare completed duels and quiet controls without treating plan choices as hits."""
import argparse
import csv
import json
from collections import Counter
from pathlib import Path
from statistics import median

from duel_defense_review import audit


def percentile(values, fraction):
    if not values:
        return ""
    data = sorted(values)
    return data[int((len(data) - 1) * fraction + .5)]


def events(record, name):
    return record.get(name) or []


def side_result(record, actor):
    strikes = [s for s in events(record, "strikes") if s["attacker"] == actor]
    hits = [s for s in strikes if s["result"] == "Hit"]
    blocks = [s for s in strikes if s["result"] == "Guarded"]
    samples = [s["pose"] for s in hits if (s.get("pose") or {}).get("held") and s["pose"].get("seen")]
    holes = [max(0, s["gapMetres"]) * 100 for s in samples]
    return dict(hits=len(hits), damage=sum(s["lost"] for s in hits), blocked=len(blocks),
                chip=sum(s["lost"] for s in blocks), dodged=sum(s["result"] == "Dodged" for s in strikes),
                guardedCounters=sum(s["result"] in ("Mikiri", "Parried") for s in strikes),
                captures=len(holes), gapsOver24=sum(g > 24 for g in holes),
                gapMeanCm=round(sum(holes) / len(holes), 2) if holes else "")


def summarize(run, record):
    # A request can be selected, paused, resumed and interrupted. Do not count it twice.
    events_by_kind = {}
    for msg in events(record, "llm"):
        if msg["requestId"] > 0:
            events_by_kind.setdefault(msg["kind"], {})[msg["requestId"]] = msg
    def ids(kind):
        return set(events_by_kind.get(kind, {}))

    launches, rows = audit(record)
    if rows and "linked_lifts" not in launches:
        raise ValueError(f"{run} predates per-launch continuation recording")
    first = rows[:11]
    requests = ids("request")
    selected = ids("selected") & requests
    latencies = [events_by_kind["selected"][i]["latencyMs"] for i in selected]
    dropped = sum(record.get(k, 0) for k in ("droppedStrikes", "droppedLaunches", "droppedPredictions",
                  "droppedModelEvents", "droppedOpponentBehaviors", "droppedPlayerStarts",
                  "droppedAirEchoes", "droppedPersonalityEvents"))
    d = dict(run=run, mode=record["modeAtExport"], version=record["rulesVersion"], outcome=record["outcome"],
             seconds=round(record["step"] * record["fixedStepSeconds"], 2),
             playerHP=record["playerHealth"], demonHP=record["demonHealth"], dropped=dropped,
             launchCount=len(rows), launchHits=sum(x["result"] == "Hit" for x in rows),
             links=launches.get("linked_lifts", 0), firstN=len(first),
             firstHits=sum(x["result"] == "Hit" for x in first),
             firstLinks=sum(bool(x.get("followable")) for x in first),
             earlyReview=sum(x["timing"] == "check_early_defense" for x in rows),
             requests=len(requests), selected=len(selected), activated=len(ids("strategy_applied") & selected),
             modelStarts=launches["model_attack_starts"], medianSelectedMs=median(latencies) if latencies else "",
             p90SelectedMs=percentile(latencies, .9))
    for side in ("Player", "Demon"):
        d.update({side.lower() + k[0].upper() + k[1:]: v for k, v in side_result(record, side).items()})
    return d


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("rounds", nargs="+", type=Path)
    p.add_argument("--csv", required=True, type=Path)
    args = p.parse_args()
    output = []
    for path in args.rounds:
        key = path.parent.parent.name if path.name == "round.json" and path.parent.name == "match" else path.stem
        output.append(summarize(key, json.loads(path.read_text(encoding="utf-8-sig"))))
    if len({row["run"] for row in output}) != len(output):
        raise ValueError("Duplicate run name")
    with args.csv.open("w", encoding="utf-8-sig", newline="") as handle:
        writer = csv.DictWriter(handle, fieldnames=list(output[0]))
        writer.writeheader()
        writer.writerows(output)
    for version in sorted({r["version"] for r in output}):
        subset = [r for r in output if r["version"] == version]
        print(version, dict(Counter(r["outcome"] for r in subset)),
              {k: sum(r[k] for r in subset) for k in ["dropped", "launchCount", "launchHits", "links",
                "earlyReview", "requests", "selected", "activated", "modelStarts", "playerHits", "demonHits"]})


if __name__ == "__main__":
    main()
