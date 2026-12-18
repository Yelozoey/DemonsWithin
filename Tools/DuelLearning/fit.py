"""Supervised LoRA on the final feed-forward down projection of the bundled Qwen GGUF.

The input to this projection is frozen. Backpropagate through the exact final
residual, RMS normalization and dequantized tied language head. Only real
branches of the game's constrained decoder receive loss. Train on Windows CPU
with NumPy, without requiring a second full-precision copy of the model.
"""
from __future__ import annotations
from collections import Counter, defaultdict
import argparse
import csv
from pathlib import Path
import json
import math
import struct
import time

import numpy as np

from corpus import digest
from worker import load
from gguf_weights import export_lora, projection, read_params
from pair_loss import pairs, paired_gradient

BASE_HASH = "183715c435899236895da3869489cc30ac241476b4971a20285b1a462818a5b4"


def captured(dataset, folder):
    rows = load(dataset)
    meta = json.loads(folder.with_suffix(".json").read_text("utf8"))
    if not meta["capture"] or meta["split"] != digest(dataset) or meta["rows"] != len(rows):
        raise ValueError("feature provenance mismatch")
    if meta.get("model", BASE_HASH) != BASE_HASH or meta.get("adapter") or meta.get("shuffled"):
        raise ValueError("training features require the frozen model and original order")
    if "features" in meta and meta["features"] != digest(folder.with_suffix(".bin")):
        raise ValueError("feature file changed")
    seen = set()
    with open(folder.with_suffix(".bin"), "rb") as f:
        while buf := f.read(12):
            number, pos, count = struct.unpack("<III", buf)
            if not (1 <= number <= len(rows) and 2 <= count <= 24 and pos < 64):
                raise ValueError("invalid branch")
            row = rows[number-1]
            seen.add(number)
            ids = np.fromfile(f, "<i4", count)
            scores = np.fromfile(f, "<f4", count)
            x = np.fromfile(f, "<f4", 8960)
            z = np.fromfile(f, "<f4", 1536)
            if len(z) != 1536:
                raise ValueError("truncated features")
            yield row, ids, scores, x, z
    if len(seen) != len(rows):
        raise ValueError("a decision is missing from the feature cache")


def normalize(z, epsilon):
    scale = 1 / np.sqrt((z*z).mean(1, keepdims=True) + epsilon)
    return z*scale, scale


def softmax(logits):
    e = np.exp(logits-logits.max(1, keepdims=True))
    return e/e.sum(1, keepdims=True)


def backward(x, embedding, scale, proj, error, hidden, b):
    dy = error @ proj
    dz = scale * (dy - embedding * (dy * embedding).mean(1, keepdims=True))
    return (dz @ b).T @ x, dz.T @ hidden


class Data:
    def __init__(self, entries, vocabulary, weights, eps):
        self.rows = [item[0] for item in entries]
        self.x = np.stack([item[3] for item in entries])
        self.z = np.stack([item[4] for item in entries])
        self.w, self.eps = weights, eps
        self.base = np.full((len(entries), len(vocabulary)), -1e8, dtype=np.float32)
        self.labels = []
        for i, (_, ids, logits, _, _) in enumerate(entries):
            idx = [vocabulary[int(token)] for token in ids]
            self.labels.append(idx[0])
            self.base[i, idx] = logits
        self.labels = np.asarray(self.labels)
        self.base_features = normalize(self.z, eps)[0]
        # The extracted graph can differ slightly in reduced precision. Require
        # a round-trip before training and retain the original branch scores.
        mask = self.base > -1e7
        drift = np.abs(self.base[mask] - (self.base_features @ self.w.T)[mask])
        print("branches", len(entries), "projection drift median/max", np.median(drift), np.max(drift), flush=True)
        if not np.isfinite(drift).all() or drift.max() > .1:
            raise ValueError("readout does not match the game")
        self.prior = softmax(self.base)
        self.ids = np.asarray([r["id"] for r in self.rows])
        self.total = int(self.ids.max())
        self.pairs = np.asarray(list(pairs(entries)), dtype=np.int64).reshape(-1,2)
        self.mask = {k: np.zeros(self.total, dtype=bool) for k in set(r["kind"] for r in self.rows)}
        self.focus = defaultdict(lambda: np.zeros(self.total, dtype=bool))
        for row in self.rows:
            self.mask[row["kind"]][row["id"]-1] = True
            if row["kind"] == "observed":
                self.focus[row["focus"]][row["id"]-1] = True

    def weights(self, synthetic, balance):
        counts = Counter((r["kind"], r["focus"]) for r in self.rows)
        branches = Counter(self.ids)
        result = []
        for r in self.rows:
            count = counts[r["kind"], r["focus"]]
            weight = (50 / max(6, count))**balance
            if r["kind"] in ("counterfactual","style_control"):
                weight *= synthetic
            result.append(weight / branches[r["id"]])
        result = np.asarray(result, dtype=np.float32)
        return result / result.mean()

    def eval(self, a, b):
        delta = (self.x @ a.T) @ b.T
        new = normalize(self.z+delta, self.eps)[0]
        logits = self.base + (new - self.base_features) @ self.w.T
        good = np.ones(self.total, bool)
        # A later correct token cannot repair a wrong prefix.
        good[self.ids[logits.argmax(1) != self.labels]-1] = False
        stats = {k: float(good[m].mean()) for k,m in self.mask.items() if m.any()}
        macro = [good[m].mean() for m in self.focus.values()]
        stats["macro"] = float(np.mean(macro))
        stats["accuracy"] = float(good.mean())
        if len(self.pairs):
            stats["paired"] = float(good[self.ids[self.pairs]-1].all(axis=1).mean())
            stats["pairs"] = len(self.pairs)
        relative = np.linalg.norm(delta,axis=1) / np.linalg.norm(self.z,axis=1)
        stats["rms_ratio"] = float(np.sqrt(np.mean(relative**2)))
        stats["max_ratio"] = float(relative.max())
        stats["loss"] = float(-np.log(np.maximum(softmax(logits)[np.arange(len(logits)), self.labels], 1e-12)).mean())
        stats["score"] = (.50*stats["observed"] + .20*stats["macro"] + .20*stats["counterfactual"] +
                          .10*stats.get("portrait", 0) - .01*stats["loss"] - .06*stats["rms_ratio"])
        if "reconstructed" in stats:
            stats["score"] = .82 * stats["score"] + .18 * stats["reconstructed"]
        return stats


def train(fit, valid, out, args):
    rng = np.random.default_rng(args.seed)
    if args.resume:
        a,b = read_params(args.resume)
        if a.shape != (args.rank,8960) or b.shape != (1536,args.rank):
            raise ValueError("incompatible initial adapter")
        if not 0 < args.initial_scale <= 1:
            raise ValueError("invalid residual warm start")
        # Shrink only the resumed update, not the frozen Qwen projection.
        # Leave room for learning without raising the perturbation limits.
        b = b * np.float32(args.initial_scale)
    else:
        if args.initial_scale != 1:
            raise ValueError("--initial-scale requires --resume")
        a = rng.normal(0, .01, size=(args.rank,8960)).astype("f")
        b = np.zeros((1536,args.rank), dtype="f")
    weights = fit.weights(args.synthetic, args.balance)
    if args.pair_weight and (not len(fit.pairs) or not len(valid.pairs) or args.pair_weight < 0):
        raise ValueError("missing pressure examples or invalid pair weight")
    params = (a,b)
    ma = [np.zeros_like(p) for p in params]
    va = [np.zeros_like(p) for p in params]
    best = -math.inf
    iterations = 0
    history = []
    zero = time.perf_counter()
    for epoch in range(args.epochs+1):
        if epoch:
            idx = rng.permutation(len(weights))
            for start in range(0,len(weights),args.batch):
                batch = idx[start:start+args.batch]
                size = len(batch)
                if args.pair_weight:
                    # Sample 8 pairs alongside each full batch of 64.
                    chosen = rng.integers(0,len(fit.pairs),size=max(1,size//8))
                    batch = np.concatenate([batch,fit.pairs[chosen].ravel()])
                x = fit.x[batch]
                if args.dropout:
                    x = x * (rng.random(x.shape,dtype="f") >= args.dropout)/(1-args.dropout)
                hidden = x @ a.T
                z = fit.z[batch] + hidden @ b.T
                y, scale = normalize(z, fit.eps)
                logits = fit.base[batch] + (y - fit.base_features[batch]) @ fit.w.T
                error = softmax(logits) - args.anchor * fit.prior[batch]
                error[np.arange(len(batch)),fit.labels[batch]] -= 1-args.anchor
                error[:size] *= (weights[batch[:size]] / size)[:,None]
                if args.pair_weight:
                    error[size:] = paired_gradient(logits[size:],fit.labels[batch[size:]]) * (
                        args.pair_weight / len(chosen))
                grads = backward(x, y, scale, fit.w, error, hidden, b)
                iterations += 1
                for p,m,v,g in zip(params,ma,va,grads):
                    m *= .9
                    m += .1*g
                    v *= .999
                    v += .001*g*g
                    p *= 1 - args.lr * .01
                    p -= args.lr * (m/(1-.9**iterations))/(np.sqrt(v/(1-.999**iterations))+1e-8)
        stats = valid.eval(a,b)
        if args.pair_weight:
            stats["score"] = .85 * stats["score"] + .15 * stats["paired"]
        if "style_control" in stats:
            stats["score"] = .95 * stats["score"] + .05 * stats["style_control"]
            # A small number of synthetic improvements must not trade away
            # the matched answers on unmodified and historical prompts.
            for category in ("observed","portrait","reconstructed"):
                stats["score"] -= .5 * (1. - stats[category])
        tr = fit.eval(a,b)
        history.append(dict(epoch=epoch, train_loss=tr["loss"],train_accuracy=tr["accuracy"],**stats))
        if epoch == 0 or epoch % 5 == 0:
            print(epoch, "train %.3f dev observed %.3f macro %.3f pairs %.3f profile %.3f dz %.3f" %
                  (tr["accuracy"], stats["observed"], stats["macro"], stats["counterfactual"],
                   stats.get("portrait",0), stats["rms_ratio"]),flush=True)
        if epoch and stats["score"] > best and stats["rms_ratio"] < .18 and stats["max_ratio"] < .55:
            best, selected = stats["score"], epoch
            export_lora(out / "duel.gguf",a,b)
    with (out/"learning.csv").open("w",newline="") as fp:
        w = csv.DictWriter(fp,fieldnames=history[0].keys())
        w.writeheader()
        w.writerows(history)
    if not math.isfinite(best):
        raise ValueError("no acceptable checkpoint")
    print("selected", selected, "score",round(best,4),"seconds",round(time.perf_counter()-zero,2),flush=True)
    return dict(best=history[selected],baseline=history[0],steps=iterations,parameters=a.size+b.size)


def run(args):
    if digest(args.model) != BASE_HASH:
        raise ValueError("not the supported original GGUF")
    out = args.output
    out.mkdir(parents=True,exist_ok=False)
    splits = [list(captured(args.dataset/(s+".jsonl"),args.cache/s)) for s in ["train","dev"]]
    indices = sorted({int(k) for split in splits for sample in split for k in sample[1]})
    table = {k:i for i,k in enumerate(indices)}
    weights, eps = projection(args.model, args.lib, indices)
    trainset,validset = (Data(split,table,weights,eps) for split in splits)
    stats = train(trainset,validset,out,args)
    if args.resume:
        stats["initial_adapter"] = digest(args.resume)
    stats.update(config={k:v for k,v in vars(args).items() if not isinstance(v,Path)},
                 base_sha256=BASE_HASH, adapter_sha256=digest(out/"duel.gguf"),
                 data_sha256=digest(args.dataset/"split.json"), matrices=["blk.27.ffn_down.weight"])
    (out/"fit.json").write_text(json.dumps(stats,indent=2),"utf8")


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    for key in ["lib","model","dataset","cache","output"]:
        ap.add_argument(key,type=Path)
    ap.add_argument("--pair-weight", type=float, default=0.0)
    ap.add_argument("--resume", type=Path, help="initialize both trainable matrices, resetting the optimizer")
    ap.add_argument("--initial-scale", type=float, default=1.0,
                    help="scale of the resumed LoRA residual before the first update")
    for key,default in dict(rank=8,seed=1216,batch=64,lr=.003,anchor=.04,epochs=25,
                            dropout=.05,synthetic=.65,balance=.45).items():
        ap.add_argument("--"+key,type=type(default),default=default)
    run(ap.parse_args())

