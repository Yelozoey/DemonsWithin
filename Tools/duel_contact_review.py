"""Review impact presentation in an exported local round, separately from damage.

gapMetres is the distance from a sampled limb to a small set of animated body
capsules. It can be negative. It is an estimate, not skin pixels or attack range.
"""
import argparse
import csv
import json
import math
import statistics
from pathlib import Path

COLUMNS = ("run", "step", "who", "clip", "space", "window", "lost", "sample",
           "targetFrame", "actualFrame", "absErrorFrames", "gapCm", "probes", "chosenFrame",
           "activeFrom", "activeTo", "selectionError", "gapBeforeCm")


def numeric(value, field):
    if type(value) not in (int, float) or not math.isfinite(value):
        raise ValueError(f"invalid {field}: {value!r}")
    return value


def review(record, run=""):
    if record.get("droppedStrikes", 0) != 0:
        raise ValueError(f"{run}: missing strikes")
    rows = []
    for hit in record["strikes"]:
        if hit["result"] != "Hit":
            continue
        row = {k: hit[k] for k in ("step", "clip", "space", "window", "lost")}
        pose = hit.get("pose") or {}
        row.update(run=run, who=hit["attacker"], sample="excluded" if "pose" in hit else "legacy")
        if pose.get("seen") and not pose.get("requested"):
            raise ValueError(f"{run}: pose without a request")
        if pose.get("requested") is True:
            row["sample"] = "unseen"
            target = numeric(pose["targetFrame"], "targetFrame")
            if target < 0:
                raise ValueError("negative target")
            row["targetFrame"] = round(target, 3)
            if pose.get("seen") is True:
                actual = numeric(pose["actualFrame"], "actualFrame")
                if actual < 0 or type(pose.get("held")) is not bool:
                    raise ValueError("invalid presentation sample")
                row.update(sample="held" if pose["held"] else "moving",
                           actualFrame=round(actual, 3), absErrorFrames=round(abs(actual - target), 3),
                           gapCm=round(numeric(pose["gapMetres"], "gapMetres") * 100, 2))
                probes = pose.get("probes", 0)
                if type(probes) is not int or not 0 <= probes <= 4:
                    raise ValueError("invalid contact sample count")
                if probes:
                    chosen = numeric(pose["chosenFrame"], "chosenFrame")
                    start = numeric(pose["activeFrom"], "activeFrom")
                    end = numeric(pose["activeTo"], "activeTo")
                    if not (pose["held"] and hit["space"] == "Ground" and start <= chosen < end
                            and start <= target < end and abs(chosen - actual) < .05):
                        raise ValueError("unconfirmed contact frame or outside active window")
                    row.update(probes=probes, chosenFrame=round(chosen, 3), activeFrom=start, activeTo=end,
                               selectionError=round(abs(chosen-actual), 3),
                               gapBeforeCm=round(numeric(pose["gapBefore"], "gapBefore")*100, 2))
        rows.append(row)
    return rows


def summary(rows):
    wanted = [r for r in rows if r["sample"] in ("held", "moving", "unseen")]
    seen = [r for r in wanted if "gapCm" in r]
    held = [r for r in seen if r["sample"] == "held"]
    text = f"{len(rows)} hits, {len(wanted)} requested, {len(seen)} seen, {len(held)} held"
    if held:
        deltas = [r["absErrorFrames"] for r in held]
        gaps = [max(0, r["gapCm"]) for r in held]
        text += (f", median absolute pose error {statistics.median(deltas):.2f}f"
                 f", mean positive-part gap {statistics.mean(gaps):.1f}cm"
                 f", >24cm {sum(g > 24 for g in gaps)}/{len(gaps)}")
    return text


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("files", type=Path, nargs="+")
    parser.add_argument("--csv", type=Path)
    opts = parser.parse_args()
    rows = []
    for path in opts.files:
        run = path.parent.parent.name if path.name == "round.json" and path.parent.name == "match" else path.stem
        rows.extend(review(json.loads(path.read_text(encoding="utf-8-sig")), run))
    print("all", summary(rows))
    for group in sorted(set(r["space"] for r in rows)):
        print(group, summary([r for r in rows if r["space"] == group]))
    if opts.csv:
        with opts.csv.open("w", newline="", encoding="utf-8-sig") as handle:
            output = csv.DictWriter(handle, fieldnames=COLUMNS)
            output.writeheader()
            output.writerows(rows)


if __name__ == "__main__":
    main()
