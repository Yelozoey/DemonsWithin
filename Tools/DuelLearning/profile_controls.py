"""Synthetic portrait controls with separate counts for training and development.

The ordering of choices is not a label. Every alternative must be supported by
the counts. The learner has to find the more diagnostic of several true claims.
"""
import argparse
from collections import Counter
import json
from pathlib import Path
import random

from corpus import identity, digest, portrait
from worker import load


def scenes(n, style):
    def basic(near, far, links, longest=2):
        return (f"起手 {n} 次，其中{style} {n} 次。接第二招 {links} 次，打到第三招 0 次。"
                f"最长 {longest} 招。起手低于 1.65 米 {near} 次，超过 2.4 米 {far} 次。")
    for close in (True,False):
        for k in (3,4):
            near,far = (n-4,k) if close else (k,n-4)
            first,last = ("近身","2.4米外") if close else ("2.4米外","近身")
            amount = "都" if k==4 else "有3次"
            move = f"最初三次都在{first}，最近四次有{k}次在{last}起手。"
            name = f"你前三次都在{first}，最近4次{amount}在{last}起手。"
            count = (n-2)//2
            desc = f"地面首击命中且能续招的 {count} 次中，续招 {count} 次，收手 0 次。"
            follow = f"地面首击命中能续招的{count}次里，你有{count}次继续追打。"
            yield basic(near,far,n)+move+desc, [name,follow]
            yield basic(near,far,n)+move, [name,f"你偏爱{style}，{n}次起手里用了{n}次。"]
        # Remove the range shift and keep the repeated tactical decision.
        for attacking in (True,False):
            close_n,far_n = (n,0) if close else (n-2,1)
            count = n-3
            chains = count if attacking else 0
            desc = basic(close_n,far_n,chains,2 if attacking else 1)
            desc += f"地面首击命中且能续招的 {count} 次中，续招 {chains} 次，收手 {count-chains} 次。"
            what = "继续追打" if attacking else "停在第一招"
            yield desc,[f"地面首击命中能续招的{count}次里，你有{count}次{what}。",f"你多在近身起手，{close_n}次不到1.65米。"]


def make(prior, heldout, destination):
    meta=json.loads((prior/"split.json").read_text("utf8"))
    old = {key: load(prior/(key+".jsonl")) for key in ("train","dev")}
    fixed = load(heldout/"test.jsonl")
    seen={identity(r) for r in old["train"]+old["dev"]+fixed}
    system=next(x["instruction"] for x in old["train"] if x["kind"]=="portrait")
    rng=random.Random(914)
    destination.mkdir(parents=True,exist_ok=False)
    for split,counts in [("train",[8,12,16]),("dev",[13])]:
        data=old[split]
        idx=0
        for n in counts:
            for style in ("拳势","弹踢","旋踢","扫踢"):
                for text,choices in scenes(n,style):
                    idx+=1
                    goal=choices[0]
                    rng.shuffle(choices)
                    if portrait(dict(openers=n, statements=choices))!=("portrait",goal):
                        raise ValueError("inconsistent profile labels")
                    row = dict(id=len(data)+1, source="spacing-controls-"+split,move=idx,step=0,
                               kind="style_control",focus="portrait",instruction=system,facts=text,
                               choices=choices,target=goal)
                    if identity(row) in seen:
                        continue
                    data.append(row)
                    seen.add(identity(row))
        path = destination/(split+".jsonl")
        path.write_text("".join(json.dumps(x,ensure_ascii=False)+"\n" for x in data),encoding="utf8")
        meta[split].update(rows=len(data),sha256=digest(path))
        print(split,len(data),Counter(x["kind"] for x in data))
    (destination/"split.json").write_text(json.dumps(meta,indent=2),encoding="utf8")


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    for key in ("prior","heldout","output"):
        parser.add_argument(key,type=Path)
    a=parser.parse_args()
    make(a.prior,a.heldout,a.output)

