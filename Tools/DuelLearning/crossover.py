"""Replay the states reached by all arms of a matched evaluation.

Neither the live answer nor the outcome is used as a label. Take only original
prompts that have a defined goal. Disallow earlier train/dev/test observations
and duplicated bouts. Keep reasons for every omission.
"""
from __future__ import annotations

import argparse
from collections import Counter
import json
from pathlib import Path

from battle import audit
from corpus import digest, identity, label, portrait
from worker import load


def unique_rows(reports, frozen, counts):
    for name, report in reports:
        for r in report["moves"]:
            options = [x["reply"] for x in r["options"]]
            goal = label(r["observation"], options)
            if not goal:
                counts["unscored"] += 1
                continue
            item = dict(source=name, move=r["id"], step=r["step"], kind="observed", focus=goal[0],
                        instruction=report["instruction"], facts=r["observation"], choices=options, target=goal[1])
            if identity(item) in frozen:
                counts["duplicate"] += 1
                continue
            frozen.add(identity(item))
            counts["observed"] += 1
            yield item
        p = report["portrait"]
        goal = portrait(p)
        if not goal:
            counts["unscored_profile"] += 1
            continue
        item = dict(source=name, move=0, step=0, kind="portrait", focus=goal[0], instruction=p["instruction"],
                    facts=p["observation"], choices=p["statements"], target=goal[1])
        if identity(item) in frozen:
            counts["duplicate_profile"] += 1
            continue
        frozen.add(identity(item))
        counts["portrait"] += 1
        yield item


def matched(pairs, weights):
    if len(weights)<2 or len(weights)!=len(set(weights)):
        raise ValueError("repeated comparison weights")
    seen=set()
    for pair in pairs:
        names=pair.split("=")
        if len(names)!=len(weights) or any(not name or Path(name).name!=name or
                                           name in (".","..") for name in names):
            raise ValueError("missing or invalid matched recording")
        for name,w in zip(names,weights,strict=True):
            if name in seen:
                raise ValueError("repeated trial")
            seen.add(name)
            yield name,w


def make(root, earlier, heldout, adapter, destination, pairs, exclude=(), reference=None, extra=()):
    inputs = (earlier/"train.jsonl", earlier/"dev.jsonl", heldout/"test.jsonl", *exclude)
    frozen = {identity(x) for path in inputs for x in load(path)}
    prior = json.loads((earlier/"split.json").read_text("utf8"))
    previous = {v for split in ("train","dev","test") for v in prior[split]["files"].values()}
    for path in exclude:
        archived = json.loads(path.with_name("split.json").read_text("utf8"))
        # Synthetic probe manifests have no additional raw bouts. Their
        # observation hashes above still count towards exclusions.
        previous.update(archived[path.stem].get("files", {}).values())
    sources, reports, counts = {}, [], Counter()
    checksum = digest(adapter)
    first = digest(reference) if reference else "base"
    weights=[first,checksum]+["base" if str(x)=="base" else digest(x) for x in extra]
    for name,expected in matched(pairs,weights):
        folder = root/name/"match"
        result = audit(folder,expected)
        value = result["raw"]
        if value in previous or value in sources.values() or name in sources:
            raise ValueError("duplicate recording " + name)
        sources[name] = value
        path, = (folder/"MoveReports").glob("*.json")
        reports.append((name, json.loads(path.read_text("utf-8-sig"))))
    samples = list(unique_rows(reports, frozen, counts))
    if not samples:
        raise ValueError("no eligible states")
    destination.mkdir(parents=True, exist_ok=False)
    path = destination/"live.jsonl"
    path.write_text("".join(json.dumps(dict(id=i,**r),ensure_ascii=False)+"\n"
                            for i,r in enumerate(samples,1)),encoding="utf8")
    meta = dict(files=sources, rows=len(samples), sha256=digest(path), counts=counts, adapter=checksum, reference=first,
                excluded_inputs=[digest(x) for x in inputs])
    if extra:
        meta["weights_by_bout"]=dict(matched(pairs,weights))
    (destination/"split.json").write_text(json.dumps({"live":meta},indent=2), encoding="utf8")
    print(len(reports), "bouts", len(samples), "unique states", dict(counts))


if __name__ == "__main__":
    cli=argparse.ArgumentParser()
    for key in ("runs","train","heldout","adapter","output"):
        cli.add_argument(key, type=Path)
    cli.add_argument("pairs", nargs="+", help="original-folder=candidate-folder")
    cli.add_argument("--exclude", type=Path, nargs="+", default=[])
    cli.add_argument("--reference",type=Path,help="previous adapter; omit for the unmodified model")
    cli.add_argument("--extra",type=Path,nargs="+",default=[],help="extra arm adapters in trial order, or base")
    args=cli.parse_args()
    make(args.runs,args.train,args.heldout,args.adapter,args.output,args.pairs,args.exclude,args.reference,args.extra)

