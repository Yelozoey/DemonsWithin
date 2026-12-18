"""Pair otherwise identical training turns differing in posture or cooldown.

The additional loss is softplus(margin - signed_logit_gap_a - signed_logit_gap_b).
Both labels have to differ. A bias toward one action cancels out across the
two examples. Ordinary per-token cross entropy still trains both decisions.
"""
from collections import defaultdict
import re

import numpy as np


STATUS = re.compile(r"架势(?:已|未)耗过半，(\d+)%。闪避冷却(已结束|还剩\d+毫秒)。")


def pairs(entries):
    """Locate the guard/dodge branch by its labels, not tokenizer-specific IDs."""
    groups = defaultdict(list)
    for i, (r, ids, *_) in enumerate(entries):
        if r["kind"] != "counterfactual" or r["focus"] not in ("escape","cover","cooldown"):
            continue
        m = STATUS.search(r["facts"])
        if not m or len(ids) != 2:
            continue
        key = (r["source"],r["move"],r["facts"][:m.start()],r["facts"][m.end():],tuple(r["choices"]))
        groups[key].append((i,r["focus"],tuple(map(int, ids)),int(m[1]),m[2]=="已结束"))
    for group in groups.values():
        for i,focus,tokens,spent,ready in group:
            if focus!="escape" or not ready or spent<50:
                continue
            for j,other,reverse,level,free in group:
                if tokens!=reverse[::-1]:
                    continue
                if other=="cover" and free and level<50:
                    yield i,j
                elif other=="cooldown" and not free and spent==level:
                    yield i,j


def paired_gradient(logits, labels, margin=5.0):
    # The two eligible tokens are reversed across the pair. All other
    # vocabulary entries remain frozen. Adjacent rows form one contrast.
    if len(logits)%2 or len(logits)!=len(labels):
        raise ValueError("incomplete training pair")
    index = np.arange(len(logits))
    opposite = labels[index ^ 1]
    if np.any(labels==opposite):
        raise ValueError("identical targets")
    score = logits[index,labels]-logits[index,opposite]
    gap = score.reshape(-1,2).sum(1)
    d = np.repeat(1/(1+np.exp(np.clip(gap-margin,-40.,40.))),2)
    grad = np.zeros_like(logits)
    grad[index,labels] = -d
    grad[index,opposite] = d
    return grad

