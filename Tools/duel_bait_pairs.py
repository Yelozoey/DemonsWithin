"""Compare identical incoming attacks under different footwork using VerifyBait CSV."""
import argparse
import csv
import json
import statistics
from collections import defaultdict
from pathlib import Path


def compare(rows):
    groups = defaultdict(dict)
    for row in rows:
        key = (row["move"], float(row["gap"]), int(row["lead"]))
        if row["verdict"] not in ("Hit", "Miss") or row["arm"] in groups[key]:
            raise ValueError(f"Unexpected result or duplicate arm {key}")
        groups[key][row["arm"]] = row
    if not groups:
        raise ValueError("Empty experiment")
    arms = set(next(iter(groups.values())))
    if not {"wait", "short", "extend"}.issubset(arms) or any(set(v) != arms for v in groups.values()):
        raise ValueError("Unpaired arms")

    def summarize(pairs):
        hits = [g for g in pairs if g["wait"]["verdict"] == "Hit"]
        def change(a, b):
            return sum(g[a]["verdict"] == "Hit" and g[b]["verdict"] == "Miss" for g in pairs)
        return dict(pairs=len(pairs), waitHits=len(hits),
                    converted={a: change("wait", a) for a in sorted(arms)},
                    newMiss=change("short", "extend"), lostMiss=change("extend", "short"),
                    medianRetreat={a: round(statistics.median(float(g[a]["retreat"]) for g in pairs), 3)
                                   for a in sorted(arms)})
    by_move = {m: summarize([g for key, g in groups.items() if key[0] == m])
               for m in sorted({k[0] for k in groups})}
    return dict(total=summarize(list(groups.values())), moves=by_move)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("csv", type=Path)
    args = parser.parse_args()
    with args.csv.open(encoding="utf-8-sig", newline="") as stream:
        print(json.dumps(compare(csv.DictReader(stream)), indent=2))
