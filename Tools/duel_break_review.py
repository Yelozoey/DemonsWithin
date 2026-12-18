"""Verify paired posture-break and retreat trials produced by editor suite 18."""
import argparse
import csv
from collections import Counter
from itertools import product
from pathlib import Path

from duel_combat_review import check_baseline, require, windows, write

BOOL = ("False", "True")
OPPONENT = [("Quick", "1.6")] + list(product(("Delayed", "Thrust"), ("1.6", "2.4", "3.2")))


def indexed(folder, name, columns, expected):
    result = {}
    with (folder / (name + ".csv")).open(encoding="utf-8-sig", newline="") as stream:
        for row in csv.DictReader(stream):
            key = tuple(row[k] for k in columns.split())
            require(key not in result, f"{name}: duplicate {key}")
            result[key] = row
    require(result.keys() == set(expected), f"{name}: incomplete grid")
    return result


def counter_summary(folder):
    keys = [(a, g, b, r, str(t)) for (a, g), b, r, t in product(
        OPPONENT, BOOL, ("Quick", "Thrust"), range(1, 51))]
    old, longer, live = [indexed(folder, name, "attack gap loaded reply delay", keys)
                         for name in ("counters", "counters-082", "counters-live")]
    changed = Counter()
    quick = {}
    for k, before in old.items():
        attack, gap, loaded, reply, delay = k
        after = live[k]
        for row, ticks in [(before, 38), (longer[k], 42), (after, 38)]:
            require(row["defense"] == ("Mikiri" if attack == "Thrust" else "Parried") and
                    row["broken"] == loaded and int(row["recovered"]) == (ticks if loaded == "True" else -1),
                    f"Wrong break {k}")
            if row["result"] == "None":
                require(row["start"] == row["contact"] == "-1" and row["damage"] == "0", f"Unresolved {k}")
            else:
                require(int(delay) <= int(row["start"]) < int(row["contact"]), f"Bad timeline {k}")
        if loaded == "False":
            require(before == longer[k] == after, f"Ordinary defense changed {k}")
        if before != after:
            require(loaded == "True" and reply == "Quick" and before["result"] == "None"
                    and after["result"] == "Hit" and int(after["contact"]) < int(after["recovered"])
                    and before["distance"] == after["distance"], f"Unintended change {k}")
            changed[attack] += 1
        if loaded == "True" and reply == "Quick":
            for label, row in (("previous", before), ("longer", longer[k]), ("live", after)):
                quick.setdefault(label, Counter())[row["result"]] += 1
    require(changed == {"Quick": 9, "Delayed": 24, "Thrust": 18}, "Changed early press coverage")
    return dict(cases=len(keys), changed=dict(changed), fist=quick)


def audit(folder):
    check_baseline(windows(folder))
    report = counter_summary(folder)
    key = "style gap loaded"
    grid = list(product("0123", ("1.6", "2.4", "3.2", "4.0"), BOOL))
    old, longer, current = [indexed(folder, name, key, grid)
                            for name in ("pressure", "pressure-082", "pressure-live")]
    require(old == current, "Break input changed attack chains")
    for k, row in old.items():
        style, _, loaded = k
        for item, frames, styles in ((row, 38, "0"), (longer[k], 42, "01")):
            require(item["broken"] == loaded and
                    item["result"] == ("Hit" if loaded == "True" and style in styles else "Guarded") and
                    int(item["recovered"]) == (frames if loaded == "True" else -1), f"Pressure {k}")
    report["pressure"] = len(grid)
    starts = list(product(("3.2", "3.6", "4.0", "4.4", "4.8"), ("0", "5")))
    grid = [(g, t, q, str(i)) for (g, t), q, i in product(starts, BOOL, range(1, 76))]
    chase = indexed(folder, "chase", "gap retreat queue delay", grid)
    report["retreat"] = {}
    for gap, t in starts:
        hit = []
        for i in range(1, 76):
            one, two = [chase[gap, t, q, str(i)] for q in BOOL]
            require(all(one[k] == two[k] for k in ("first", "distance", "missStep")), "Unmatched retreat")
            for row in (one, two):
                if row["first"] == "Hit":
                    require(row["result"] == "Caught" and row["pressed"] == "-1", "False reply")
                else:
                    require(row["first"] == "Miss" and
                            int(row["pressed"]) == int(row["missStep"]) + i, "Reply shifted")
            if one["result"] == two["result"] == "Hit":
                hit.append(i)
        expected = [] if gap == "3.2" or (gap, t) in (("3.6", "5"), ("4.8", "0")) else list(range(9, 66))
        require(hit == expected, f"Timing changed {gap} {t}")
        report["retreat"][gap + "/" + t] = dict(commonHitSteps=hit, first=one["first"])
    commands = ("attack", "idle", "guard", "override", "reset", "early", "interrupt")
    controls = indexed(folder, "controls", "style command", product("0123", commands))
    for (_, cmd), row in controls.items():
        require(int(row["warningSteps"]) > 0 and bool(row["reply"]) == (cmd in ("attack", "override"))
                and (cmd != "override" or row["reply"] == "Thrust")
                and row["first"] == ("Hit" if cmd in ("attack", "override") else "None"),
                f"Unexpected input {cmd}")
    report["controls"] = len(controls)
    trials = [("Counter", "False", "1", answer) for answer in BOOL]
    trials.extend([("Retreat", "False", "1", "True"), ("Retreat", "True", "1", "True"),
                   ("Retreat", "True", "10", "True"), ("Retreat", "False", "10", "False")])
    practice = indexed(folder, "practice", "mode double wait answer", trials)
    for (_, chain, wait, answer), row in practice.items():
        success = answer == "True" and (chain == "False" or wait == "10")
        require((int(row["damage"]) > 0) == success and (int(row["taken"]) > 0) != success,
                "Wrong practice result")
    report["practice"] = len(practice)
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    root = parser.parse_args().folder
    write(root / "break-report.json", audit(root))
