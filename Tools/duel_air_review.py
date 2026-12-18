"""Audit a player's actual airborne follow-through, grouped by launcher.

The game may award an opportunity even when the player presses nothing. A
reported hit needs a matching action start and a resolved strike. An additional
damage window never creates a new action. Designed for complete local exports.
"""
import argparse
import csv
import json
from pathlib import Path

from duel_defense_review import audit, check


def verify_receipt(receipt, row):
    """Compare the live HUD counters with an independent replay of the event log."""
    if not receipt.get("airAudited"):
        return
    for key in ("airStart", "firstClip", "airStrikes", "airHits", "firstContact", "firstResult",
                "dive", "landing", "landingResult", "damageAfterLift"):
        check(receipt.get(key) == row[key], f"Live {key} disagrees with events at {row['start']}")
    nearest, axis = row["nearestStep"], row["axis"]
    if nearest:
        check(row["start"] <= nearest <= row["end"], "Clearance outside the active attack")
        check(axis in {"Contact", "Wall", "Side", "Range", "Height", "Behind"} and
              receipt["clearance"] >= 0, "Invalid nearest point")
    if row["result"] in {"Hit", "Guarded", "Parried"}:
        check(axis == "Contact" and nearest and receipt["clearance"] == 0, "Contact without intersection")
    if row["result"] == "Miss":
        check(axis not in {"Contact", "Unmeasured"} and nearest, "No miss geometry")


def review(record):
    _, attempts = audit(record)
    if not attempts:
        return []
    check(record.get("droppedPlayerStarts") == 0 and record.get("droppedInput") == 0,
          "Re-export a match with complete player starts and input history")
    starts = record["playerStarts"]
    check(all(a["step"] < b["step"] for a, b in zip(starts, starts[1:])), "Ambiguous action order")
    starts_by_step = {a["step"]: i for i, a in enumerate(starts)}
    self_hits = [s for s in record["strikes"] if s["attacker"] == "Player"]
    interruptions = [s["step"] for s in record["strikes"] if s["attacker"] == "Demon" and s["result"] == "Hit"]
    inputs = record["input"]
    duration = record["fixedStepSeconds"]
    rows = []
    for a in attempts:
        step, end = a["start"], a["end"]
        check(step in starts_by_step, f"Unmatched launch at {step}")
        index = starts_by_step[step]
        start = starts[index]
        check(start["clip"] == a["clip"] and start["segment"] == 1, f"Wrong launch at {step}")
        check("followable" in a, "Old export without link opportunities")
        row = dict(start=step, end=end, form=start.get("form",""), result=a["result"],
                   lifted=bool(a["lifted"]), traded=bool(a.get("traded")), ko=bool(a["knockout"]),
                   opportunity=bool(a["followable"]), inputAt=0, airStart=0, startMs="", airStrikes=0,
                   airHits=0, firstContact=0, firstResult="", dive=0, landing=0, landingResult="",
                   killedBy="", sequence="", damageAfterLift=0, outcome="", firstClip="",
                   nearestStep=a.get("nearestStep", 0), axis=a.get("nearestAxis", ""),
                   clearanceCm=round(a["clearance"]*100, 2) if a.get("nearestStep") else "")
        rows.append(row)
        if not row["opportunity"]:
            row["outcome"] = "knockout" if row["ko"] else "trade" if row["traded"] else a["result"]
            verify_receipt(a, row)
            continue

        # Exclude a fresh jump, a later exchange and any hits after interruption.
        cutoff = min([record["step"]+1] + [v+1 for v in interruptions if v > end] +
                     [c["step"] for c in inputs if c["step"] > end and c["phase"] == "Consumed"
                      and c["action"] in {"Jump", "AirOpener", "BlinkStrike"}])
        sequence = []
        for j in range(index+1, len(starts)):
            action = starts[j]
            at = action["step"]
            if at >= cutoff:
                break
            next_step = min(cutoff, starts[j+1]["step"] if j+1 < len(starts) else cutoff)
            resolved = [s for s in self_hits if at <= s["step"] < next_step and s["clip"] == action["clip"]]
            dive = [s for s in resolved if s["space"] == "Ground" and s["action"] == "AirDive"]
            if dive:
                check(len(dive) == 1 and dive[0]["window"] == 0, "Ambiguous dive landing")
                press = next((e["step"] for e in inputs if end < e["step"] <= at and
                              e["phase"] == "Consumed" and e["action"] == "AirDive"), None)
                check(press is not None, f"Landing without dive at {at}")
                row.update(dive=press, landing=dive[0]["step"], landingResult=dive[0]["result"])
                if dive[0]["result"] == "Hit":
                    row["damageAfterLift"] += dive[0]["lost"]
                sequence.append("Dive/" + row["landingResult"])
                cutoff = next_step
                break
            if action["segment"] == 1:
                cutoff = at
                break
            check(at > end and action["segment"] == 2 + row["airStrikes"],
                  f"Broken air segment at {at}")
            check(all(s["space"] == "Air" for s in resolved), f"Non-air strike at {at}")
            check(len({s["window"] for s in resolved}) == len(resolved), f"Repeated window at {at}")
            contacts = [s for s in resolved if s["result"] == "Hit"]
            # A move can connect through its second window even when the
            # first window was evaded. Count the move just once.
            contact = next(iter(contacts or resolved), None)
            result = contact["result"] if contact else "unresolved"
            if not row["airStart"]:
                row.update(airStart=at, firstClip=action["clip"], startMs=round(1000 * duration * (at-end)),
                           firstContact=contact["step"] if contact else 0, firstResult=result)
            row["airStrikes"] += 1
            row["airHits"] += int(bool(contacts))
            row["damageAfterLift"] += sum(s["lost"] for s in contacts)
            sequence.append(action["clip"] + "/" + result)
        taps = [c for c in inputs if step < c["step"] < cutoff and
                c["action"] in {"Quick", "Branch", "BranchLeft", "BranchRight", "AirDive"} and
                c["phase"] in {"Buffered", "Consumed", "Expired", "Canceled", "Superseded"}]
        if taps:
            row["inputAt"] = taps[0]["step"]
            if not row["airStart"]:
                row["killedBy"] = next((c["phase"] for c in taps if c["phase"] in
                                         {"Canceled", "Expired", "Superseded"}), "")
            if not row["dive"]:
                row["dive"] = next((c["step"] for c in taps if c["action"] == "AirDive" and
                                    c["phase"] == "Consumed"), 0)
        row["sequence"] = "|".join(sequence)
        row["outcome"] = ("air_hit" if row["airHits"] else "air_failed" if row["airStart"]
                          else "direct_dive" if row["dive"] else "tap_only" if taps else "no_followup")
        verify_receipt(a, row)
    return rows


def summary(rows):
    carried = [r for r in rows if r["opportunity"]]
    return dict(launches=len(rows), landed=sum(r["result"] == "Hit" for r in rows),
                opportunities=len(carried), started=sum(bool(r["airStart"]) for r in carried),
                connected=sum(r["firstResult"] == "Hit" for r in carried),
                airMoves=sum(r["airStrikes"] for r in carried), airHits=sum(r["airHits"] for r in carried),
                dives=sum(bool(r["dive"]) for r in carried),
                grounded=sum(r["landingResult"] == "Hit" for r in carried))


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("files", type=Path, nargs="+")
    p.add_argument("--csv", type=Path, required=True)
    args = p.parse_args()
    combined = []
    for path in args.files:
        rows = review(json.loads(path.read_text(encoding="utf-8-sig")))
        name = path.parent.parent.name if path.name == "round.json" else path.stem
        print(name, summary(rows))
        combined.extend(dict(run=name, **row) for row in rows)
    if combined:
        with args.csv.open("w", encoding="utf-8-sig", newline="") as output:
            writer = csv.DictWriter(output, fieldnames=list(combined[0]))
            writer.writeheader()
            writer.writerows(combined)


if __name__ == "__main__":
    main()

