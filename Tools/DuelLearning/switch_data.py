"""Fixed-history tests for a style switch before the next ground opener.

The two variants use the same current streak, number of changes, total
openers, menu, posture and scene. Only the length of the *completed*
streaks changes. Totals allow a longer, unrelated earlier history in both
variants. No future combat event supplies a training label.
"""
import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path
import random
import re

from corpus import PERIOD, SWITCH, digest, identity, label
from impact_data import RESERVED, append, held, make, write
from worker import load

TRAIN = ("bt10-r6-twice", "bt10-r6-thrice", "bt10-r6-long", "bt10-r6-stop",
         "bt11-r6-five", "bt11-r6-cautious", "bt11-r6-short", "bt11-r6-stall")
DEV = ("bt10-r6-double", "bt10-r6-pattern", "bt11-r6-four", "bt11-r6-careful")
EXCLUDE = RESERVED + ("cross06/live", "controls06/impact")
TOTAL = re.compile(r"本局对手起手(\d+)次。")


RELATION = re.compile(r"这轮与之前一样长。|这轮比之前少\d+次。")


def relation(period, streak):
    if not 1 <= streak <= period:
        raise ValueError("invalid active streak")
    return "这轮与之前一样长。" if period == streak else f"这轮比之前少{period-streak}次。"


def variants(row, rng, step=1):
    """Change past evidence, never the present action or the offered replies."""
    if row["kind"] != "observed" or SWITCH not in row["choices"]:
        return []
    text = row["facts"]
    match, total = PERIOD.search(text), TOTAL.search(text)
    if (not match or len(PERIOD.findall(text)) != 1 or not total or len(TOTAL.findall(text)) != 1
            or int(match[1]) < 3 or not 1 <= int(match[3]) <= int(match[2]) or step < 1
            or int(total[1]) < int(match[1])*int(match[2])+int(match[3])):
        raise ValueError(("unsupported switch", row["source"], row["move"]))
    now = int(match[3])
    count = rng.randint(3, min(10, int(match[1])+2))
    # Keep at least one unrelated prefix streak before all matching runs.
    minimum = count*(now+step)+now+1
    full = max(int(total[1]), minimum) + rng.randint(0, 5)
    fixed = TOTAL.sub(f"本局对手起手{full}次。", text)
    result = []
    for control, length in enumerate((now+step, now)):
        fragment = f"最近{count}次换流式前，都连续用原流式起手{length}次。当前流式已连续起手{now}次。"
        facts = PERIOD.sub(fragment, fixed)
        if RELATION.search(facts):
            facts = RELATION.sub(relation(length, now), facts)
        target = label(facts, row["choices"])
        if not target:
            return []
        result.append(dict(row, kind="switch_control", facts=facts, focus=target[0],
                           target=target[1], control=control))
    if result[1]["target"] != SWITCH or result[0]["target"] == SWITCH:
        return []  # immediate danger takes precedence
    return result


def contrasts(observed, frozen, seed, step=1):
    stats = Counter()
    for row in observed:
        if row["kind"] != "observed" or SWITCH not in row["choices"]:
            continue
        rng = random.Random(f'{seed}/{row["source"]}/{row["move"]}/{step}')
        for _ in range(30):
            group = variants(row, rng, step)
            if not group:
                stats["pressure_or_unclear"] += 1
                break
            if not any(identity(g) in frozen for g in group):
                stats["paired"] += 1
                yield from group
                break
        else:
            stats["duplicate"] += 1
    print("switch controls", dict(stats))


def pairs(rows):
    grouped = defaultdict(list)
    for row in rows:
        if row["kind"] != "switch_control" or SWITCH not in row["choices"]:
            raise ValueError("invalid change probe")
        grouped[row["source"], row["move"]].append(row)
    for key, group in grouped.items():
        group.sort(key=lambda r: r["control"])
        if [r["control"] for r in group] != [0, 1]:
            raise ValueError(("missing twin", key))
        shared = set()
        for row in group:
            text = row["facts"]
            match, total = PERIOD.search(text), TOTAL.search(text)
            if (not match or not total or len(PERIOD.findall(text)) != 1 or len(TOTAL.findall(text)) != 1
                    or int(match[1]) < 3 or int(total[1]) <= int(match[1])*int(match[2])+int(match[3])
                    or not 1 <= int(match[3]) <= int(match[2])
                    or (match[2] == match[3]) != (row["control"] == 1)
                    or (row["target"] == SWITCH) != (row["control"] == 1)
                    or label(text, row["choices"]) != (row["focus"], row["target"])):
                raise ValueError(("unjustified label", key))
            suffix = text[match.end(2):]
            if RELATION.search(text):
                if (len(RELATION.findall(text)) != 1 or
                        not text[match.end():].startswith(relation(int(match[2]), int(match[3])))):
                    raise ValueError(("wrong comparison", key))
                suffix = RELATION.sub("#", suffix)
            shared.add((row["instruction"], tuple(row["choices"]), text[:match.start(2)], suffix))
        if len(shared) != 1:
            raise ValueError(("different scene", key))
        yield group


def probes(source, output, holdouts, seed=121733, step=1):
    frozen, _ = held([source, *holdouts])
    rows = []
    for row in contrasts(load(source), frozen, seed, step):
        if not append(rows, row, frozen):
            raise ValueError("probe overlaps earlier input")
    n = sum(1 for _ in pairs(rows))
    if not n:
        raise ValueError("no complete probe pair")
    output.mkdir(parents=True, exist_ok=False)
    info = write(rows, output/"switch.jsonl")
    info.update(seed=seed, step=step, groups=n, source=digest(source),
                excluded_inputs=[digest(p) for p in holdouts])
    (output/"split.json").write_text(json.dumps({"switch": info}, indent=2), encoding="utf8")


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("root", type=Path)
    p.add_argument("source", type=Path)
    p.add_argument("output", type=Path)
    p.add_argument("--probes", action="store_true")
    p.add_argument("--step", type=int, default=1)
    p.add_argument("--exclude", type=Path, nargs="+", default=[])
    args = p.parse_args()
    excluded = [args.root/"weightlab"/(p+".jsonl") for p in EXCLUDE]+args.exclude
    if args.probes:
        probes(args.source, args.output, excluded, step=args.step)
    else:
        make(args.root, args.source, args.output, excluded, TRAIN, DEV, contrasts=contrasts)
