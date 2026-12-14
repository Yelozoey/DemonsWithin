"""Replay response predictions and export one labeled example per eligible exchange."""

import argparse
from collections import defaultdict, deque
from contextlib import closing
import gzip
import hashlib
import heapq
import json
from pathlib import Path
import sqlite3
from tempfile import TemporaryDirectory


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


RETREAT_MEMORY = 24.0
MOVEMENT_WINDOW = .16


def visible_window(event):
    return (event.get("windupSeconds") or 0) >= MOVEMENT_WINDOW - .0001


def track_retreat(memory, event, short_wait):
    # Only completed exchanges enter this second history. A short wait alone
    # cannot distinguish staying still from running out of movement time.
    band = event["distance"]
    if short_wait is not None:
        if event.get("radialMetres", 0) >= .01 or event["response"] != "Wait":
            short_wait.clear()
        elif not visible_window(event) and (event.get("windupSeconds") or 0) >= .08 and band in memory:
            if band in short_wait:
                del memory[band]
                short_wait.remove(band)
            else:
                short_wait.add(band)
        else:
            short_wait.discard(band)
    if event["response"] == "Retreat" and visible_window(event):
        ticks = max(0, (event.get("responseStep") or 0) - event["startStep"])
        memory[event["distance"]].append((event["startStep"], event["endStep"], ticks))
    elif event["response"] not in ("Wait", "Retreat"):
        memory.clear()
    elif event["response"] == "Wait" and visible_window(event):
        memory.pop(event["distance"], None)


def forecast_retreat(strict, memory, event, step_seconds, *, minimum=2, seconds=RETREAT_MEMORY):
    if (strict["state"] != "observe" or not visible_window(event)
            or event.get("startPlayerPhase") != "Ready"
            or strict.get("lastResponse") not in (None, "Retreat")):
        return strict
    recent = [(start, ticks) for start, end, ticks in memory.get(event["distance"], ())
              if 0 <= (event["startStep"] - end) * step_seconds <= seconds + .0001]
    if not recent or min(t for _, t in recent) * step_seconds > event["windupSeconds"] + step_seconds + .0001:
        return strict
    evidence = [start for start, _ in recent]
    return {"basis": "rangeWindup", "samples": len(evidence), "response": "Retreat",
            "lastResponse": "Retreat", "state": "ready" if len(evidence) >= minimum else "tentative",
            "evidence": evidence}


def replay(record, *, strategy="recorded", minimum=2, seconds=RETREAT_MEMORY, guard_seconds=0):
    if strategy not in ("recorded", "strict", "transfer", "beforeReset"):
        raise ValueError("Unknown replay strategy")
    step_seconds = record["fixedStepSeconds"]
    if minimum not in (1, 2, 3) or not 0 < seconds <= RETREAT_MEMORY:
        raise ValueError("Invalid transfer settings")
    retreats = defaultdict(lambda: deque(maxlen=max(2, minimum)))
    short_wait = set() if strategy == "transfer" else None
    history = defaultdict(lambda: deque(maxlen=LIMIT))
    pending = []
    last_guard = None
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
            completed, _, previous_key, previous = heapq.heappop(pending)
            if previous["response"] == "Guard":
                last_guard = completed
            history[previous_key].append((completed, previous["response"]))
            if strategy in ("transfer", "beforeReset"):
                track_retreat(retreats, previous, short_wait)
        recent = [(step, response) for step, response in history[key]
                  if (start - step) * step_seconds <= MEMORY_SECONDS + .0001]
        stored = item.get("prediction")
        recorded = (strategy == "recorded" and isinstance(stored, dict)
                    and stored.get("state") in ("ready", "observe", "recheck", "tentative"))
        decision = stored if recorded else predict(recent)
        if recorded and item.get("sharedRetreatSteps"):
            decision = {**stored, "basis": "rangeWindup", "evidence": item["sharedRetreatSteps"]}
            decision.pop("probability", None)  # Not a calibrated probability.
        if strategy in ("transfer", "beforeReset"):
            # Offline only. The current reaction and future guards must not change this threshold.
            guarded = (guard_seconds > 0 and last_guard is not None and
                       (start - last_guard) * step_seconds <= guard_seconds + .0001)
            decision = forecast_retreat(decision, retreats, item, step_seconds,
                                        minimum=max(2, minimum) if guarded else minimum, seconds=seconds)
        yield {
            "startStep": start, "endStep": end, "seconds": round(start * step_seconds, 2),
            "opener": key[0], "clip": key[1], "range": key[2], "metres": item.get("startMetres"),
            "playerPhase": item.get("startPlayerPhase"), "actual": item["response"], "result": item.get("result"),
            "responseStep": item.get("responseStep"), "origin": "recorded" if recorded else "replayed",
            "prediction": decision, "windupSeconds": item.get("windupSeconds"),
            "history": [{"ageSeconds": round((start - step) * step_seconds, 3), "response": response}
                        for step, response in recent],
        }
        heapq.heappush(pending, (end, index, key, item))


def metrics(examples):
    scored = [row for row in examples if row["prediction"].get("state") == "ready"]
    return {"eligible": len(examples), "predictions": len(scored),
            "correct": sum(row["prediction"].get("response") == row["actual"] for row in scored)}


def split_by_client(db, destination):
    """Hold out whole installations. Keep unfinished rounds out of both sets."""
    matches = {}
    clients = set()
    excluded = defaultdict(int)
    for payload, in db.execute("SELECT payload FROM matches ORDER BY rowid"):
        record = json.loads(gzip.decompress(payload))
        client = record.get("clientId")
        match = record.get("matchId")
        if record.get("validationRun"):
            excluded["validation"] += 1
        elif any(v for k, v in record.items() if k.startswith("dropped")):
            excluded["truncated"] += 1
        elif record.get("outcome") not in ("win", "loss", "draw"):
            excluded["unfinished"] += 1
        elif not client or not match:
            excluded["missingIdentity"] += 1
        elif match in matches:
            raise ValueError("Duplicate match ID")
        else:
            examples = list(replay(record))
            if not examples:
                excluded["noExamples"] += 1
                continue
            group = hashlib.sha256(client.encode()).hexdigest()
            clients.add(group)
            matches[match] = (group, record.get("gameVersion"), record.get("rulesVersion"), examples)
    if len(clients) < 2:
        raise ValueError("Need eligible finished matches from at least two installations")
    if destination.exists():
        raise FileExistsError(destination)
    held_out = set(sorted(clients)[:max(1, len(clients) // 5)])
    manifest = {"excluded": dict(excluded)}
    with TemporaryDirectory(dir=destination.parent) as stage:
        root = Path(stage) / "dataset"
        root.mkdir()
        for name, groups in (("train", clients - held_out), ("evaluation", held_out)):
            counts = {"clients": len(groups), "matches": 0, "examples": 0}
            with (root / (name + ".jsonl")).open("w", encoding="utf-8") as stream:
                for match, (group, game, rules, examples) in matches.items():
                    if group not in groups:
                        continue
                    counts["matches"] += 1
                    for example in examples:
                        labels = {key: example.pop(key) for key in ("actual", "result", "endStep", "responseStep")}
                        row = {"matchId": match, "group": group, "gameVersion": game, "rulesVersion": rules,
                               "observation": example, "labels": labels}
                        stream.write(json.dumps(row, ensure_ascii=False) + "\n")
                        counts["examples"] += 1
            manifest[name] = counts
        (root / "manifest.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
        root.rename(destination)
    print(json.dumps(manifest))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--db", required=True, type=Path)
    output = parser.add_mutually_exclusive_group()
    output.add_argument("--out", type=Path, help="Write training JSONL. Omit to report coverage only.")
    output.add_argument("--split-dir", type=Path, help="New directory for installation-disjoint train/evaluation data")
    args = parser.parse_args()
    counts = {"matches": 0, "eligible": 0, "predictions": 0, "correct": 0}
    source = args.db.resolve(strict=True).as_uri() + "?mode=ro"
    with closing(sqlite3.connect(source, uri=True, timeout=3)) as db:
        if args.split_dir:
            split_by_client(db, args.split_dir)
            return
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
