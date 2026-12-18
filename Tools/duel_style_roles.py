"""Audit Unity suite 19. Run against the folder of CSV records, no third-party packages."""
import argparse
import csv
import itertools
import json
from collections import Counter
from pathlib import Path

FLAGS = ("False", "True")
STYLES = ("Fist", "Snap Kick", "Spin Kick", "Sweep Kick")
ROLES = {"guardLow": (0, "Baseline"), "idle": (0, "Baseline"), "guard": (1, "PressureGuard"),
         "left": (2, "CoverSide"), "right": (2, "CoverSide"),
         "back": (3, "CatchRetreat"), "broken": (0, "FastOpening"),
         "rush": (0, "ExpectRush")}


def check(value, message):
    if not value:
        raise ValueError(message)


def read(folder, name):
    with (folder / (name + ".csv")).open(encoding="utf-8-sig", newline="") as data:
        return list(csv.DictReader(data))


def grid(rows, columns, expected):
    keys = [tuple(row[k] for k in columns.split()) for row in rows]
    check(len(keys) == len(set(keys)) and set(keys) == set(expected), "Incomplete or duplicate " + columns)
    return dict(zip(keys, rows))


def replies(rows):
    history = []
    def pattern():
        return "Rush" if history[-2:] == [True, True] else "Wait" if history[-2:] == [False, False] else "Unknown"
    check([int(x["delay"]) for x in rows] == [1, 8, 1, 9, 10, 12, 1, 2, 2], "Missing reply case")
    for row in rows:
        before = pattern()
        chain = before == "Rush"
        check(row["prior"] == before and row["double"] == str(chain), "History leaked or stale")
        early = int(row["delay"]) <= 8
        history.append(early)
        check(pattern() == row["after"], "Read mismatch")
        check((int(row["damage"]), int(row["taken"])) == ((0, 12) if chain and early else (24, 0)),
              "Wrong contact")
    return [r["prior"] for r in rows]


def audit(folder):
    cases = read(folder, "roles")
    gaps = ("1.6", "2.4", "3.2", "3.6", "4.0", "4.4", "4.8")
    positions = [(s, g, m, str(t)) for s, g, m in itertools.product("0123", gaps,
                 ("idle", "guard", "back", "left", "right"))
                 for t in (range(0, 11, 2) if m not in ("idle", "guard") else (0,))]
    indexed = grid(cases, "style gap move delay", positions)
    roles = {}
    for idx, name in enumerate(STYLES):
        idle = indexed[str(idx), "1.6", "idle", "0"]
        block = indexed[str(idx), "1.6", "guard", "0"]
        sample = [row for row in cases if int(row["style"]) == idx]
        check(all(x["clip"] == idle["clip"] and 0 < int(x["first"]) <= int(x["last"]) < int(x["ready"])
                  for x in sample), "Move changed")
        roles[name] = dict(clip=idle["clip"], first=int(idle["first"]), last=int(idle["last"]),
                           ready=int(idle["ready"]), guardPressure=float(block["pressure"]),
                           damage=int(idle["damage"]),
                           coverage={m: sum(int(x["hits"]) > 0 for x in sample if x["move"] == m)
                                     for m in ("back", "left", "right")})
    choices = grid(read(folder, "choices"), "scenario adaptive", itertools.product(ROLES, FLAGS))
    for (scenario, adaptive), row in choices.items():
        idx, why = ROLES[scenario] if adaptive == "True" else (0, "Baseline")
        check(row["reason"] == why and row["first"] == roles[STYLES[idx]]["clip"], "Choice mismatch " + scenario)
        if why == "ExpectRush":
            check(row["second"] == "Lucy_Fist05_2_Root", "Expected actual second punch")
    expected = replies(read(folder, "replies"))
    scripts = ("guard", "strafe", "retreat", "rush", "wait", "switch", "circleReply", "stepOut", "stepBait")
    live = grid(read(folder, "live"), "script seed legacy", itertools.product(scripts, map(str, range(8)), FLAGS))
    result = {}
    variants = {name: grid(read(folder, name), "script seed legacy",
                           itertools.product(scripts, map(str, range(8)), ("False",)))
                for name in ("pursuit", "noRush", "wide")}
    for script in scripts:
        run = result[script] = {}
        for name, raw in (("old", live), ("new", live), *variants.items()):
            legacy = str(name == "old")
            batch = [raw[script, str(seed), legacy] for seed in range(8)]
            for row in batch:
                count = sum(int(row[k]) for k in ("guard", "side", "back", "recovery", "rush"))
                check(0 <= count == int(row["adjusted"]) <= int(row["attacks"]), "Bad role count")
                check(name not in ("old", "pursuit") or count == 0, "Role active in comparison")
                check(name != "noRush" or int(row["rush"]) == 0, "Rush in disabled comparison")
                check(int(row["windows"]) <= int(row["misses"]), "Extra windows")
                check(int(row["confirmed"]) <= int(row["rush"]) <= int(row["reads"]), "Missing evidence")
            run[name] = {
                col: sum(int(row[col]) for row in batch)
                for col in "attacks adjusted guard side back recovery rush misses windows dealt taken reads confirmed".split()}
    check(result["strafe"]["new"]["attacks"] > result["strafe"]["old"]["attacks"]
          and result["strafe"]["new"]["dealt"] > 0, "Circular pursuit failed")
    check(result["guard"]["new"]["dealt"] >= result["guard"]["old"]["dealt"], "Guard regression")
    for k, row in live.items():
        if k[2] != "False" or int(row["rush"]) > 0:
            continue
        check(variants["noRush"][k] == row, "Trial changed without read: " + str(k))
    return dict(styles=roles, practice=expected, live=result, roleChecks=len(choices), cases=len(cases))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    path = parser.parse_args().folder
    report = audit(path)
    (path / "roles-report.json").write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
