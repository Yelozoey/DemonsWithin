"""Fit a single new coordinate of Qwen's final FFN for a switch forecast.

The opponent, legal moves and decoder are unchanged. The new coordinate
predicts a correction from hidden activations to the margin of a possible
style switch vs the strongest rival. Other train-time token directions
stay orthogonal. No observation labels or cadence rules enter inference.
"""
import argparse
from collections import Counter
import json
from pathlib import Path

import numpy as np

from corpus import SWITCH, digest
from fit import BASE_HASH, Data, captured, normalize
from fit_impacts import learn_features, project
from gguf_weights import export_lora, projection, read_params
from switch_data import pairs
from worker import load


def action_token(entries):
    yes, no = set(), set()
    for row, ids, *_ in entries:
        if SWITCH in row["choices"]:
            (yes if row["target"] == SWITCH else no).add(int(ids[0]))
    unique = yes - no
    if len(unique) != 1:
        raise ValueError("missing single independent switch branch")
    token = next(iter(unique))
    if any((SWITCH in row["choices"]) != (token in ids)
           for row, ids, *_ in entries if row["kind"] not in ("portrait", "style_control") and
           (row["target"] == SWITCH or token in ids)):
        raise ValueError("ambiguous output token")
    return token


def branch_system(data, token, a, b):
    ix = np.flatnonzero(data.base[:, token] > -1e7)
    rows = [data.rows[j] for j in ix]
    for j, item in zip(ix, rows):
        if SWITCH not in item["choices"] or (item["target"] == SWITCH) != (data.labels[j] == token):
            raise ValueError("token collides with a different reply")
    values = data.x[ix]
    state = data.z[ix] + (values @ a.T) @ b.T
    norm, scale = normalize(state, data.eps)
    scores = data.base[ix] + (norm - data.base_features[ix]) @ data.w.T
    other = scores.copy()
    other[:, token] = -1e8
    prior = (scores[:, token]-other.max(1)).astype(np.float64)
    sign = np.where(data.labels[ix] == token, 1., -1.)
    # Several answers can describe one opener. Avoid rewarding long, busy
    # exchanges simply because both actors asked for more decisions.
    weights = branch_weights(rows)
    return values.astype(np.float64)*scale, prior, sign, weights


def episode(row):
    import re
    number = re.search(r"本局对手起手(\d+)次。", row["facts"])
    return (row["source"], number[1] if number else row["move"])


def branch_weights(rows):
    names = [(r["kind"], *episode(r)) for r in rows]
    counts = Counter(names)
    return np.asarray([1./np.sqrt(counts[k]) for k in names], dtype=np.float64)


def measure(rows, groups, data, a, b):
    result = data.eval(a, b)
    norm, _ = normalize(data.z + (data.x @ a.T) @ b.T, data.eps)
    scores = data.base + (norm - data.base_features) @ data.w.T
    bad = set(data.ids[scores.argmax(1) != data.labels].tolist())
    tag = lambda r: ("due" if r["target"] == SWITCH else "danger" if
                     r["focus"] in ("cover","cooldown","escape") else "early")
    sub = [r for r in rows if SWITCH in r["choices"] and r["kind"] in ("observed", "switch_replay")]
    for name in ("due", "early", "danger", "legacy"):
        selected = ([r for r in rows if SWITCH not in r["choices"]] if name == "legacy" else
                    [r for r in sub if tag(r) == name])
        result[name] = sum(r["id"] not in bad for r in selected)
        result[name+"_rows"] = len(selected)
    result["contrasts"] = sum(all(r["id"] not in bad for r in pair) for pair in groups)
    result["contrasts_total"] = len(groups)
    return result


def eligible(stats, base):
    return (stats["rms_ratio"] < .18 and stats["max_ratio"] < .55 and
            all(stats[k] >= base[k] for k in ("legacy", "observed", "reconstructed", "portrait",
                                               "style_control", "counterfactual", "paired", "danger")) and
            stats["contrasts"] > base["contrasts"] and stats["due"] > base["due"])


def ranking(stats):
    recall = lambda k: stats[k]/max(1, stats[k+"_rows"])
    overall = stats["contrasts"]/stats["contrasts_total"]
    return (min(recall("due"), recall("early"), overall),
            recall("due") + recall("early") + overall, stats["accuracy"], -stats["loss"])


def run(args):
    if digest(args.model) != BASE_HASH:
        raise ValueError("base model mismatch")
    a,b = read_params(args.initial)
    raw, dev = [list(captured(args.data/(k+".jsonl"), args.cache/k)) for k in ("train","dev")]
    vocab = sorted({int(t) for split in (raw, dev) for _, ids, *_ in split for t in ids})
    lookup = {t: j for j,t in enumerate(vocab)}
    w, eps = projection(args.model, args.lib, vocab)
    seen = sorted({lookup[int(t)] for _, ids, *_ in raw for t in ids})
    token = action_token(raw)
    index = lookup[token]
    vec = project(w, seen, [index])
    fit, held = (Data(split, lookup, w, eps) for split in (raw, dev))
    x, prior, sign, weights = branch_system(fit, index, a, b)
    rows = load(args.data/"dev.jsonl")
    groups = list(pairs(r for r in rows if r["kind"] == "switch_control"))
    old = measure(rows, groups, held, a, b)
    if not groups or not min(old["due_rows"], old["early_rows"]):
        raise ValueError("incomplete development coverage")
    margins = [2.,4.,6.,9.,12.]
    target = sign[:,None] * np.maximum(0., np.asarray(margins)[None,:] - (prior*sign)[:,None])
    all_targets = np.column_stack((target, sign[:,None]*margins-prior[:,None]))
    trials, winner = [], None
    best = None
    for ridge in (.00001,.0001,.001,.01,.1,1.):
        updates = learn_features(x*weights[:,None], all_targets*weights[:,None], ridge)
        for j, row in enumerate(updates):
            aa = np.vstack((a,row[None,:].astype("f")))
            bb = np.hstack((b,vec.astype("f")))
            stats = measure(rows, groups, held, aa, bb)
            info = dict(ridge=ridge, margin=margins[j%len(margins)], symmetric=j >= len(margins),
                        eligible=bool(eligible(stats, old)), **stats)
            trials.append(info)
            rank = ranking(info)
            if info["eligible"] and (best is None or rank > best):
                winner = (aa,bb,info)
                best = rank
    args.output.mkdir(parents=True, exist_ok=False)
    metadata = dict(base_sha256=BASE_HASH, initial_adapter=digest(args.initial),
                    data_sha256=digest(args.data/"split.json"), token=token, rows=len(x),
                    positives=int(np.sum(sign>0)), trained_parameters=x.shape[1], protected=len(seen)-1,
                    baseline=old, grid=trials)
    if winner:
        aa,bb,info = winner
        file = args.output/"duel.gguf"
        export_lora(file, aa, bb)
        metadata.update(adapter_sha256=digest(file), best=info, parameters=aa.size+bb.size)
    (args.output/"fit.json").write_text(json.dumps(metadata,indent=2),encoding="utf8")
    print("training", len(x), "old", old, "best", metadata.get("best"))


if __name__ == "__main__":
    cli = argparse.ArgumentParser()
    for k in ("lib", "model", "data", "cache", "initial", "output"):
        cli.add_argument(k, type=Path)
    run(cli.parse_args())
