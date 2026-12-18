"""Compare guarding and sidestepping when the menu also contains style reads.

Controls are marked synthetic. Only use previously observed *two-contact*
openers to reconstruct a style history around that opener. The action menu
and known history stay fixed within each group of four self-state variations.
"""
import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path
import random
import re

from corpus import (BLOCK, DODGE, DOUBLE, EXPOSED, PROTECTED, DANGER, SWITCH,
                    HIGH, LOW, COUNTER, LINK, COPY, PERIOD, digest, identity, label)
from impact_data import PATTERN, append, held, status, write
from return_data import RESERVE, replay
from switch_data import TOTAL, relation
from worker import load


OPEN = re.compile(r"(旋踢|扫踢)起手重复(\d+)次。")
RECENT = re.compile(r"最近改用(?:旋踢|扫踢)连续\d+次。")
SIMPLE = re.compile(r"架势(?:已|未)耗过半，\d+%。闪避冷却(?:已结束|还剩\d+毫秒)。(?:" +
                    re.escape(HIGH)+"|"+re.escape(LOW)+")")
END = "答案："


def histories(raw, early):
    """Give a recorded double-hit history three matched earlier streaks.

    This is a constructed contrast, never a new bout. The repeat count is
    for this opener. It is deliberately consistent with the current run.
    """
    text = raw["facts"]
    if raw["kind"] != "observed" or DOUBLE not in text or SWITCH in raw["choices"]:
        return None
    if tuple(raw["choices"]) not in ((BLOCK,DODGE,COPY,COUNTER),(BLOCK,DODGE,LINK,COUNTER)):
        return None
    found, total = OPEN.search(text), TOTAL.search(text)
    if (not found or not total or PERIOD.search(text) or "上次被骗" in text or
            not text.startswith("对手"+found[1]+"第1段。") or len(PATTERN.findall(text)) != 1):
        return None
    streak = int(found[2])
    if not 3 <= streak <= 6:
        return None
    interval = streak + int(early)
    history = (f"最近3次换流式前，都连续用原流式起手{interval}次。"
               f"当前流式已连续起手{streak}次。" + relation(interval,streak))
    text = RECENT.sub("", text)
    text = TOTAL.sub(f"本局对手起手{max(int(total[1]),3*interval+streak+1)}次。",text)
    facts = OPEN.sub(lambda m: history+m[0],text)
    choices = raw["choices"][:2]+[SWITCH]+raw["choices"][2:]
    focus, target = label(facts,choices)
    return replay(dict(raw,facts=facts,choices=choices,focus=focus,target=target),True)


def options(row, seed):
    text=row["facts"]
    if (not {BLOCK,DODGE,SWITCH}.issubset(row["choices"]) or not PERIOD.search(text)
            or not text.endswith(END)):
        return []
    rng=random.Random(f"{seed}/{identity(row)}")
    low,mid,high=rng.randint(0,49),rng.randint(50,71),rng.randint(73,99)
    cool=rng.randrange(1,47)*20+10
    doubled=DOUBLE in text
    if doubled:
        # Deliberately pit a known second hit against the temptation to
        # dodge merely because more than half the posture bar was used.
        prior=rng.choice(EXPOSED)
        other=rng.choice(PROTECTED)
        parts=[DOUBLE+prior+status(mid,0), DOUBLE+other+status(mid,0),
               DOUBLE+prior+status(high,0), DOUBLE+prior+status(high,cool)]
        pattern=PATTERN
    else:
        parts=[status(low,0)+LOW, status(mid,0)+LOW,
               status(high,0).replace(DANGER,HIGH), status(high,cool).replace(DANGER,HIGH)]
        pattern=SIMPLE
    if len(pattern.findall(text)) != 1:
        raise ValueError("unrecognized risk evidence")
    result=[]
    for number,part in enumerate(parts):
        source=pattern.sub(part,text)
        focus,target=label(source,row["choices"])
        result.append(dict(row,facts=source,kind="risk_control",focus=focus,target=target,
                           control=number,risk_source=identity(row),risk_seed=seed))
    return result


def groups(rows):
    data=defaultdict(list)
    for r in rows:
        if r["kind"]!="risk_control":
            raise ValueError("unknown risk case")
        data[(r["risk_source"],r["risk_seed"])].append(r)
    for _,group in data.items():
        group.sort(key=lambda r:r["control"])
        if [r["control"] for r in group]!=[0,1,2,3]:
            raise ValueError("incomplete risk test")
        first=group[0]
        doubled=DOUBLE in first["facts"]
        pattern=PATTERN if doubled else SIMPLE
        template=pattern.sub("",first["facts"])
        if (not PERIOD.search(template) or not {BLOCK,DODGE,SWITCH}.issubset(first["choices"]) or
                len(set(identity(x) for x in group))!=4):
            raise ValueError("invalid risk group")
        for r in group:
            if (any(r[k]!=first[k] for k in ("source","move","step","instruction","choices"))
                  or len(pattern.findall(r["facts"]))!=1 or pattern.sub("",r["facts"])!=template
                  or label(r["facts"],r["choices"])!=(r["focus"],r["target"])):
                raise ValueError("mixed condition")
        if ([r["target"] for r in (group[0],group[2],group[3])] != [BLOCK,DODGE,BLOCK]
             or (group[1]["target"] in (BLOCK,DODGE))==doubled):
            raise ValueError("unfounded pressure target")
        yield group

def build(source,destination,excluded,probe=False):
    blocked,_=held(excluded)
    metadata=json.loads((source/"split.json").read_text("utf8"))
    names=("live",) if probe else ("train","dev")
    originals={name:load(source/(name+".jsonl"))for name in names}
    for records in originals.values():
        for r in records:
            if identity(r) in blocked:
                raise ValueError("non-independent source")
            blocked.add(identity(r))
    outcome={} if probe else metadata
    destination.mkdir(parents=True,exist_ok=False)
    for name,rows in originals.items():
        added=[]
        counts=Counter()
        for raw in rows:
            if raw["kind"] not in ("observed","switch_replay"):
                continue
            bases=[raw]
            if SWITCH not in raw["choices"]:
                bases=[histories(raw,early) for early in (False,True)]
            for base in bases:
                if base is None:
                    continue
                family="double" if DOUBLE in base["facts"] else "ordinary"
                repeats=1 if probe or family=="double" else 4
                for j in range(repeats):
                    for attempt in range(50):
                        cases=options(base,(121769 if probe else 121712)*1000+j*50+attempt)
                        if not cases:
                            break
                        if any(identity(e) in blocked for e in cases):
                            continue
                        for ex in cases:
                            if not append(added,ex,blocked):
                                raise ValueError("risk collision")
                        counts[family]+=1
                        break
        checks=list(groups(added))
        if not checks:
            raise ValueError("no risk comparisons")
        key="risk" if probe else name
        out=added if probe else rows+[dict(r,id=len(rows)+r["id"])for r in added]
        spec=outcome.setdefault(key,{})
        spec.update(write(out,destination/(key+".jsonl")),risk_groups=counts,
                    prior=digest(source/(name+".jsonl")),reserved=[digest(p) for p in excluded],
                    risk_targets=Counter(r["target"] for r in added))
        print(name,len(out),dict(counts),spec["risk_targets"])
    (destination/"split.json").write_text(json.dumps(outcome,indent=2,ensure_ascii=False),encoding="utf8")


if __name__=="__main__":
    p=argparse.ArgumentParser()
    for name in ("root","source","output"):
        p.add_argument(name,type=Path)
    p.add_argument("--exclude",type=Path,nargs="+",default=[])
    p.add_argument("--probes",action="store_true")
    args=p.parse_args()
    reserved=RESERVE+("cross08/live","controls08/return")
    build(args.source,args.output,[args.root/(s+".jsonl") for s in reserved]+args.exclude,args.probes)
