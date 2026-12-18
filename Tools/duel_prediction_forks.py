"""Compare separately recorded real-time matches without equating unlike histories.

Use --before N for a probe that diverges after N actual player openers. The
prefix key covers starter identity, start step, and the opponent's committed
response. It does not assert identical model requests or identical positions.
"""
import argparse
import csv
from hashlib import sha256
import json
from pathlib import Path

from duel_defense_review import audit, check
from duel_style_review import review


def digest(obj):
    data = json.dumps(obj, sort_keys=True, separators=(",", ":")).encode("utf-8")
    return sha256(data).hexdigest()


def compare(record, count):
    audit(record)
    plans = {e["plan"]: e for e in review(record)}
    check(record.get("droppedPlayerStarts") == 0, "Incomplete history of player starts")
    moves = [a for a in record["playerStarts"] if a["segment"] == 1]
    check(3 <= count <= len(moves), "Missing player prefix")
    steps = [a["step"] for a in moves]
    check(all(a < b for a, b in zip(steps, steps[1:])), "Misordered player starts")
    prefix = [(s["step"], s["clip"]) for s in moves[:count]]
    current = moves[count] if count < len(moves) else None
    presses = [s for s in record["strikes"] if s["attacker"] == "Player" and current and
               current["step"] <= s["step"] < (steps[count+1] if len(steps)>count+1 else record["step"]+1)
               and s["clip"] == current["clip"]]
    row = dict(prefix=digest(prefix), starts=" ".join(map(str, steps[:count])), claim="", context="", modelInput="",
               request=0, selected=0, plan=0, periodMs=0, expected=0, committed=0, applied=0, side=0,
               verdict="", attempt=current["step"] if current else 0, deltaMs="", move=current["clip"] if current else "",
               resolution=presses[0]["step"] if presses else 0, result=presses[0]["result"] if presses else "",
               lastStep=record["step"])
    bets = [w for w in record.get("predictions", ()) if w.get("trigger") == "interval" and
            w["third"] == prefix[-1][0] and w["choice"] == "step" and w["plan"] > 0]
    if not bets:
        return row
    check(len(bets) == 1, "Ambiguous forecast")
    bet, = bets
    times = [bet[k] for k in ("first", "second", "third")]
    check(times == steps[count-3:count] and all(m[1] == bet["clip"] for m in prefix[-3:]),
          "Forecast used a different sequence")
    plan = plans[bet["plan"]]
    check(plan["stepBooked"] == bet["committed"] and plan["stepStarted"] == bet["applied"],
          "Unmatched commitment")
    check(not current or bet["committed"] < current["step"], "Prediction was retrospective")
    requests = [m for m in record["llm"] if m["requestId"] == bet["plan"] and m["kind"] == "request"]
    check(len(requests) == 1 and requests[0]["step"] < bet["committed"], "Bad request provenance")
    context = json.loads(requests[0]["contextJson"])
    sent = json.loads(requests[0]["modelContext"])
    check(context["style"]["periodMs"] == sent["playerStyle"]["periodMs"], "Model saw a different period")
    row.update(plan=bet["plan"], request=requests[0]["step"], selected=plan["selected"],
               periodMs=context["style"]["periodMs"], context=digest(context), modelInput=digest(sent),
               verdict=bet["outcome"])
    for key in ("expected", "committed", "applied", "side"):
        row[key] = bet[key]
    if current:
        row["deltaMs"] = round(1000 * record["fixedStepSeconds"] * (current["step"] - bet["expected"]))
    if bet["applied"] and (not current or bet["applied"] < current["step"]):
        row["claim"] = digest([prefix, bet["choice"], bet["side"], bet["expected"],
                               bet["committed"], bet["applied"], record["fixedStepSeconds"], record["rulesVersion"]])
    return row


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("files", nargs="+", type=Path)
    p.add_argument("--before", required=True, type=int)
    p.add_argument("--csv", required=True, type=Path)
    args = p.parse_args()
    rows = []
    for path in args.files:
        match = json.loads(path.read_text(encoding="utf-8-sig"))
        row = compare(match, args.before)
        rows.append(dict(run=path.stem, **row))
        print(path.stem, row["claim"][:12] or "unmatched", row["modelInput"][:12], row["deltaMs"], row["result"], row["verdict"])
    with args.csv.open("w", encoding="utf-8-sig", newline="") as stream:
        writer = csv.DictWriter(stream, rows[0])
        writer.writeheader()
        writer.writerows(rows)


if __name__ == "__main__":
    main()
