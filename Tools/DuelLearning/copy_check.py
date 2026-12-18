"""Matched imitation-feedback probes. Freeze the new fights before generating them.

Each group changes only the result of a previously attempted imitation. Preserve
the menu, player's observed move, distance, timing and the model instruction.
One variant may be an exact replay, which counts only once in the group.
"""
from collections import Counter
import argparse
import csv
import json
from pathlib import Path

from corpus import identity, label, digest
from interrupted import histories
from worker import load

CONDITIONS = ("interrupted", "twice", "hit", "unknown")


def expand(rows, frozen):
    for row in rows:
        if row["kind"] != "observed" or row["focus"] not in ("change", "pair"):
            continue
        facts = list(histories(row))
        if len(facts) != 4:
            continue
        group = []
        for condition, text in zip(CONDITIONS, facts):
            target = label(text, row["choices"])
            if not target:
                break
            topic, goal = target
            group.append(dict(row, kind="counterfactual", facts=text, condition=condition,
                              anchor=row["id"], replay=text == row["facts"], focus=topic, target=goal))
        if [x["focus"] for x in group] != ["change", "change", "pair", "pair"]:
            continue
        keys = set(map(identity, group))
        if len(keys) == len(group) and not keys.intersection(frozen):
            frozen.update(keys)
            yield group


def make(live, prior, destination):
    rows = load(live)
    frozen = {identity(x) for path in prior for x in load(path)}
    if frozen.intersection(map(identity, rows)):
        raise ValueError("live inputs not independent")
    probes = [dict(x, group=i) for i, group in enumerate(expand(rows, frozen), 1) for x in group]
    if not probes:
        raise ValueError("no new matched imitation groups")
    destination.mkdir(exist_ok=False, parents=True)
    path = destination / "history.jsonl"
    path.write_text("".join(json.dumps(dict(x, id=i), ensure_ascii=False) + "\n"
                            for i, x in enumerate(probes, 1)), encoding="utf8")
    raw = {identity(r) for r in rows}
    meta = dict(input=digest(live), excluded=[digest(p) for p in prior], groups=len(probes)//4,
                shared_with_live=sum(identity(x) in raw for x in probes), rows=len(probes), sha256=digest(path))
    (destination / "split.json").write_text(json.dumps(dict(history=meta), indent=2), "utf8")
    print(meta["groups"], "groups of four,", meta["shared_with_live"], "also in live replay")


def score(source, files):
    rows = {r["id"]:r for r in load(source)}
    if not rows or len(rows) % 4:
        raise ValueError("broken groups")
    for path in files:
        meta = json.loads(path.with_suffix(".json").read_text("utf8"))
        if meta["split"] != digest(source) or meta["capture"] or meta["rows"] != len(rows):
            raise ValueError("wrong model run")
        seen = set()
        totals, passed = Counter(), Counter()
        with path.open(encoding="utf-8-sig") as fp:
            for answer in csv.DictReader(fp):
                key = int(answer["id"])
                expected = rows[key]
                if (key in seen or answer["target"] != expected["target"] or
                        answer["answer"] not in expected["choices"] or answer["source"] != expected["source"]):
                    raise ValueError("mismatched model answer")
                seen.add(key)
                good = answer["answer"] == expected["target"]
                totals[expected["condition"]] += good
                passed[expected["group"]] += good
        if seen != rows.keys():
            raise ValueError("missing responses")
        print(path.stem, "all four", sum(v == 4 for v in passed.values()), "/", len(passed),
              "total", sum(totals.values()), "/", len(seen), "each", *[totals[c] for c in CONDITIONS])


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("source", type=Path)
    parser.add_argument("files", nargs="+", type=Path)
    parser.add_argument("--output", type=Path)
    opts = parser.parse_args()
    if opts.output:
        make(opts.source, opts.files, opts.output)
    else:
        score(opts.source, opts.files)
