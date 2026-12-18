"""Replay a compact count comparison on earlier reports before trying it live.

Keep the previous train/dev prefix byte-identical. A prompt computed from a
recorded observation is a replay, not an additional live observation.
"""
import argparse
from collections import Counter
import json
from pathlib import Path
import re

from corpus import PERIOD, digest, identity, label
from impact_data import held, write
from switch_data import EXCLUDE, RELATION, pairs, relation
from worker import load


REDUNDANT = re.compile(r"最近改用(?:拳势|弹踢|旋踢|扫踢)连续(\d+)次。")

def render(text):
    match = PERIOD.search(text)
    if not match:
        return text
    if len(PERIOD.findall(text)) != 1 or RELATION.search(text):
        raise ValueError("comparison repeated")
    period, streak = int(match[2]), int(match[3])
    if any(int(n)!=streak for n in REDUNDANT.findall(text)):
        raise ValueError("current streak changed")
    return REDUNDANT.sub("", text[:match.end()]) + relation(period, streak) + text[match.end():]


def convert(row):
    text = render(row["facts"])
    if text == row["facts"]:
        return row
    if label(text,row["choices"]) != (row["focus"],row["target"]):
        raise ValueError("a comparison cannot change the training label")
    return dict(row, facts=text, kind="switch_replay" if row["kind"]=="observed" else row["kind"],
                replay_of=identity(row))


def make(root, original, prior, output, exclude=()):
    metadata = json.loads((original/"split.json").read_text(encoding="utf8"))
    frozen,_ = held([root/(x+".jsonl") for x in EXCLUDE]+list(exclude))
    output.mkdir(parents=True, exist_ok=False)
    for name in ("train","dev"):
        file = original/(name+".jsonl")
        earlier = load(prior/file.name)
        raw = load(file)
        if raw[:len(earlier)] != earlier:
            raise ValueError("earlier observations changed")
        revised, changed = [], Counter()
        for row in raw:
            new = convert(row) if row["id"]>len(earlier) else row
            if identity(new) in frozen:
                raise ValueError(("duplicate replay",name,row["id"]))
            frozen.add(identity(new))
            if row != new:
                changed[new["kind"]]+=1
            revised.append(new)
        n = sum(1 for _ in pairs(r for r in revised if r["kind"]=="switch_control"))
        metadata[name].update(write(revised,output/file.name), derived=digest(file),
                              comparison_replays=changed)
        print(name,len(revised),dict(changed),"pairs",n)
    (output/"split.json").write_text(json.dumps(metadata,indent=2),encoding="utf8")


if __name__=="__main__":
    ap=argparse.ArgumentParser()
    for key in ("root","original","prior","output"):
        ap.add_argument(key,type=Path)
    ap.add_argument("--exclude",nargs="+",type=Path,default=[])
    x=ap.parse_args()
    make(x.root,x.original,x.prior,x.output,x.exclude)
