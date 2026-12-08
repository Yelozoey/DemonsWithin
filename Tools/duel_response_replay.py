"""Replay response predictions and export one labeled example per eligible exchange."""

import argparse
from collections import defaultdict, deque
from contextlib import closing
import gzip
import heapq
import json
from pathlib import Path
import sqlite3


# Keep these values in sync with DuelResponseModel. Older clients have no recorded prediction.
RESPONSES = ("Wait", "EarlyParry", "Parry", "Mikiri", "Dodge", "Guard", "Attack", "Retreat", "Approach", "Strafe")
LIMIT, MEMORY_SECONDS, RETENTION, PRIOR = 8, 7.5, .60, .08


def predict(history):
    last = history[-1][1] if history else None
    result = {"state": "observe", "samples": len(history), "lastResponse": last}
    if len(history) < 2:
        return result
    if last != history[-2][1]:
        return {**result, "state": "recheck"}
    votes, total = 0.0, 0.0
    for _, response in history:
        votes = votes * RETENTION + (response == last)
        total = total * RETENTION + 1
    probability = (votes + PRIOR) / (total + len(RESPONSES) * PRIOR)
    if probability >= .50:
        result.update(state="ready", response=last, probability=round(probability, 2))
    return result


def replay(record):
    step_seconds = record["fixedStepSeconds"]
    history = defaultdict(lambda: deque(maxlen=LIMIT))
    pending = []
    samples = [item for item in record["opportunities"] if isinstance(item, dict) and
               item.get("status") == "Eligible" and item.get("response") in RESPONSES and
               isinstance(item.get("opener"), str) and isinstance(item.get("clip"), (str, type(None))) and
               item.get("distance") in ("Near", "Mid", "Far") and
               type(item.get("startStep")) is int and type(item.get("endStep")) is int and
               0 <= item["startStep"] <= item["endStep"]]
    for index, item in enumerate(sorted(samples, key=lambda item: (item["startStep"], item["endStep"]))):
        start, end = item["startStep"], item["endStep"]
        key = (item.get("opener"), item.get("clip"), item.get("distance"))
        while pending and pending[0][0] <= start:
            completed, _, previous_key, response = heapq.heappop(pending)
            history[previous_key].append((completed, response))
        recent = [(step, response) for step, response in history[key]
                  if (start - step) * step_seconds <= MEMORY_SECONDS + .0001]
        stored = item.get("prediction")
        recorded = isinstance(stored, dict) and stored.get("state") in ("ready", "observe", "recheck")
        yield {
            "startStep": start, "endStep": end, "seconds": round(start * step_seconds, 2),
            "opener": key[0], "clip": key[1], "range": key[2], "metres": item.get("startMetres"),
            "playerPhase": item.get("startPlayerPhase"), "actual": item["response"], "result": item.get("result"),
            "responseStep": item.get("responseStep"), "origin": "recorded" if recorded else "replayed",
            "prediction": stored if recorded else predict(recent),
            "history": [{"ageSeconds": round((start - step) * step_seconds, 3), "response": response}
                        for step, response in recent],
        }
        heapq.heappush(pending, (end, index, key, item["response"]))


def metrics(examples):
    scored = [row for row in examples if row["prediction"].get("state") == "ready"]
    return {"eligible": len(examples), "predictions": len(scored),
            "correct": sum(row["prediction"].get("response") == row["actual"] for row in scored)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--db", required=True, type=Path)
    parser.add_argument("--out", type=Path, help="Write training JSONL. Omit to report coverage only.")
    args = parser.parse_args()
    counts = {"matches": 0, "eligible": 0, "predictions": 0, "correct": 0}
    source = args.db.resolve(strict=True).as_uri() + "?mode=ro"
    with closing(sqlite3.connect(source, uri=True, timeout=3)) as db:
        def export(out=None):
            for payload, in db.execute("SELECT payload FROM matches ORDER BY rowid"):
                record = json.loads(gzip.decompress(payload))
                if record.get("validationRun") or record.get("droppedOpportunities"):
                    continue
                examples = list(replay(record))
                counts["matches"] += 1
                for key, count in metrics(examples).items():
                    counts[key] += count
                if out is None:
                    continue
                identity = {key: record.get(key) for key in ("matchId", "clientId", "gameVersion", "rulesVersion", "arena")}
                for row in examples:
                    out.write(json.dumps({**identity, **row}, ensure_ascii=False) + "\n")

        if args.out is None:
            export()
        else:
            with args.out.open("x", encoding="utf-8") as out:
                export(out)
    print(json.dumps(counts))


if __name__ == "__main__":
    main()
