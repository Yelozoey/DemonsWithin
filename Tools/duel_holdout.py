"""Compare local Ollama choices on frozen request windows from G01's held-out matches."""
import argparse
import gzip
import hashlib
import json
import math
from pathlib import Path
import sqlite3
from statistics import median
from time import perf_counter
import urllib.request

PROMPT = (
    "Demon. Return compact JSON with one offered goal and 2-4 unique branches from it. "
    "Branches are ordered by current availability: ready first, unmarked next, wait or blocked last. "
    "Keep a predicted opening as a fallback. Use chase_far before slide marked sprint. "
    "Evade pressure then punish, chase retreat, probe stillness. "
    "Prefer preferredGoal when two reactions match the same move and range. "
    'Use one line exactly in this format: {"goal":"GOAL","branches":["FIRST","SECOND"]}. '
    "Add a third or fourth distinct fallback if useful."
)


def held_out(db, split):
    def rows(name):
        with (split / (name + ".jsonl")).open(encoding="utf8") as file:
            return [json.loads(line) for line in file]

    train, test = rows("train"), rows("evaluation")
    for key in ("matchId", "group"):
        if {r[key] for r in train} & {r[key] for r in test}:
            raise ValueError("Split overlaps: " + key)
    wanted = {r["matchId"]: r["group"] for r in test}
    for payload, in db.execute("SELECT payload FROM matches ORDER BY rowid"):
        game = json.loads(gzip.decompress(payload))
        match = game["matchId"]
        if match not in wanted:
            continue
        if wanted.pop(match) != hashlib.sha256(game["clientId"].encode()).hexdigest():
            raise ValueError("Wrong installation")
        for event in game["llm"]:
            if event["kind"] != "request":
                continue
            window = json.loads(event["contextJson"])
            if window["toStep"] > event["step"]:
                raise ValueError("Window includes future information")
            yield match, event["requestId"], window
    if wanted:
        raise ValueError("Missing evaluation matches")


def schema(goals):
    names = [offer["goal"] for offer in goals]
    branches = sorted({b for offer in goals for b in offer["branches"]})
    return {"type": "object", "properties": {
        "goal": {"type": "string", "enum": names},
        "branches": {"type": "array", "minItems": 2, "maxItems": 4,
                     "items": {"type": "string", "enum": branches}}},
        "required": ["goal", "branches"], "additionalProperties": False}


def valid(answer, goals):
    if not isinstance(answer, dict) or set(answer) != {"goal", "branches"}:
        return False
    choices = {g["goal"]: g["branches"] for g in goals}
    branches = answer["branches"]
    return (isinstance(answer["goal"], str) and answer["goal"] in choices and
            isinstance(branches, list) and 2 <= len(branches) <= 4 and
            all(isinstance(b, str) for b in branches) and len(set(branches)) == len(branches)
            and set(branches).issubset(choices[answer["goal"]]))


def ask(url, name, row):
    data = {"model": name, "stream": False, "format": schema(row["context"]["goals"]),
            "messages": [{"role": "system", "content": PROMPT},
                         {"role": "user", "content": json.dumps(row["context"], separators=(",", ":"))}],
            "options": {"temperature": 0, "num_ctx": 2048, "num_predict": 96, "seed": 1214}}
    body = json.dumps(data).encode()
    request = urllib.request.Request(url, body, {"Content-Type": "application/json"})
    start = perf_counter()
    with urllib.request.urlopen(request, timeout=90) as response:
        result = json.load(response)
    elapsed = round(1000 * (perf_counter() - start), 2)
    raw = result["message"]["content"]
    try:
        answer = json.loads(raw)
    except ValueError:
        answer = None
    legal = valid(answer, row["context"]["goals"])
    return {"ms": elapsed, "valid": legal, "raw": raw, "tokens": result.get("eval_count"),
            "sameGoal": legal and answer["goal"] == row["rule"]["goal"],
            "sameFirst": legal and answer["goal"] == row["rule"]["goal"] and
            answer["branches"][0] == row["rule"]["branches"][0]}


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--db", type=Path, required=True)
    cli.add_argument("--split-dir", type=Path, required=True)
    cli.add_argument("--port", type=int, default=18772)
    cli.add_argument("--models", nargs=2, default=["qwen2.5:1.5b", "qwen3:4b-instruct-2507-q4_K_M"])
    cli.add_argument("--out", type=Path, required=True)
    args = cli.parse_args()
    if args.out.exists() or len(set(args.models)) != 2:
        cli.error("Use a new output path and two different local models")
    rows = []
    with sqlite3.connect(args.db.resolve().as_uri() + "?mode=ro", uri=True) as db:
        for match, request, window in held_out(db, args.split_dir):
            first = window["goals"][0]
            rule = {"goal": first["goal"], "branches": first["branches"][:2]}
            if not valid(rule, window["goals"]):
                raise ValueError("Invalid first-offer rule")
            rows.append({"match": match, "request": request, "context": window,
                         "rule": rule, "replies": {}})
    if not rows:
        cli.error("No held-out requests")
    report = {"prompt": PROMPT, "windows": len(rows), "matches": len({r["match"] for r in rows}),
              "multipleGoals": sum(len(r["context"]["goals"]) > 1 for r in rows), "models": {}}
    for name in args.models:
        url = f"http://127.0.0.1:{args.port}/api/chat"
        warmup = ask(url, name, rows[0])
        for row in rows:
            row["replies"][name] = ask(url, name, row)
        replies = [r["replies"][name] for r in rows]
        times = sorted(r["ms"] for r in replies)
        report["models"][name] = {
            **{key: sum(r[key] for r in replies) for key in ("valid", "sameGoal", "sameFirst")},
            "warmupMs": warmup["ms"], "medianMs": median(times),
            "p90Ms": times[math.ceil(.9 * len(times)) - 1], "over3s": sum(t > 3000 for t in times)}
    print(json.dumps(report, ensure_ascii=False))
    with args.out.open("x", encoding="utf8") as file:
        json.dump({**report, "rows": rows}, file, ensure_ascii=False, indent=2)


if __name__ == "__main__":
    main()
