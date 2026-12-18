"""Train from actual interrupted imitations, plus explicitly labelled control states."""
import argparse
from collections import Counter
from pathlib import Path
import json
import random
import re

from corpus import digest, examples, identity, label, LINK, COUNTER, LOW, HIGH
from feedback import ONCE, TWICE, FAILED, HIT
from pair_loss import STATUS
from worker import load

SINGLE="在相似距离模仿这套，最近一次没打中。对手用第二招打断了我。"
DOUBLE="在相似距离模仿这套，最近两次都被对手第二招打断。"
TRAIN=("bs01-r3-far","bp01-base-left","bp01-base-rapid","bp02-base-spin","bp02-base-punch")
DEV=("bs01-r3-shift","bs01-r3-wait","bl09-triple","bp02-base-mix")


def histories(row):
    text, choices = row["facts"],row["choices"]
    if LINK not in choices or COUNTER not in choices or "上次被骗" in text or "改等收招反击后" in text:
        return
    if "常接同样第二招" not in text or "习惯" in text:
        return
    for old in (SINGLE,DOUBLE,ONCE+HIT,ONCE+FAILED,TWICE+HIT,TWICE+FAILED):
        text=text.replace(old,"")
    # Keep the option set unchanged. A known success or no comparable attempt
    # is a negative control for a failed copy in this exact context.
    end=re.search("架势.耗过半|对手地面连续攻击|防线快崩|我打空后|答案：",text)
    if not end:
        raise ValueError("unrecognized observation")
    for message in (SINGLE,DOUBLE,ONCE+HIT,""):
        yield text[:end.start()]+message+text[end.start():]


def posture(text,rng):
    original=STATUS.sub("",text)
    cue=LOW if LOW in original else HIGH if HIGH in original else ""
    if not cue:
        return
    for low,high in [(6,49),(50,71),(73,98)]:
        used=rng.randint(low,high)
        desc=("架势已耗过半" if used>=50 else "架势未耗过半")+f"，{used}%。"
        pressure=HIGH if used>=72 else LOW
        yield original.replace(cue,desc+"闪避冷却已结束。"+pressure)
        if low>=50:
            delay=rng.randint(1,47)*20+10
            yield original.replace(cue,desc+f"闪避冷却还剩{delay}毫秒。"+pressure)


def controls(row,rng):
    def example(facts):
        focus,goal=label(facts,row["choices"])
        return dict(row,kind="counterfactual",facts=facts,focus=focus,target=goal)
    for facts in histories(row):
        if facts!=row["facts"]:
            yield example(facts)
    if row["focus"] in ("cover","escape","cooldown"):
        for facts in posture(row["facts"],rng):
            yield example(facts)
        # Vary the earlier story as well. The current threat still takes
        # priority when a player has just started the next observed segment.
        variants=list(histories(row))
        if variants:
            for facts in posture(rng.choice(variants[:2]),rng):
                yield example(facts)


def make(root,previous,output,holdouts):
    original=json.loads((previous/"split.json").read_text("utf8"))
    blocks=[load(p) for p in holdouts]
    frozen={identity(r) for rows in blocks for r in rows}
    earlier={name for rows in blocks for name in (r["source"] for r in rows)}
    for p in holdouts:
        s=json.loads(p.with_name("split.json").read_text("utf8"))[p.stem].get("files",{})
        earlier.update(s.keys())
        earlier.update(s.values())
    groups={k:load(previous/(k+".jsonl")) for k in ("train","dev")}
    for name,lst in groups.items():
        for row in lst:
            h=identity(row)
            if h in frozen:
                raise ValueError("prior inputs overlap "+name)
            frozen.add(h)
        files=original[name]["files"]
        earlier.update(files.keys())
        earlier.update(files.values())
    output.mkdir(parents=True,exist_ok=False)
    rng=random.Random(12172)
    # Give original observations from BOTH splits precedence over any controls.
    staged={}
    for name,sources in [("train",TRAIN),("dev",DEV)]:
        rows=[]
        for tag in sources:
            file,=(root/tag/"match"/"MoveReports").glob("*.json")
            checksum=digest(file)
            if tag in earlier or checksum in earlier:
                raise ValueError("duplicate or reserved bout "+tag)
            earlier.update([tag,checksum])
            original[name]["files"][tag]=checksum
            report=json.loads(file.read_text("utf-8-sig"))
            if not report["complete"]==report["valid"]==len(report["moves"]):
                raise ValueError("incomplete source")
            rows.extend(r for r in examples(tag,report,report["instruction"]) if r["kind"]=="observed")
        staged[name]=rows
        for row in rows:
            if identity(row) not in frozen:
                frozen.add(identity(row))
                groups[name].append(dict(row,id=len(groups[name])+1))
    for name,lst in groups.items():
        for row in staged[name]:
            for ex in controls(row,rng):
                h=identity(ex)
                if h in frozen:
                    continue
                frozen.add(h)
                lst.append(dict(ex,id=len(lst)+1))
        path=output/(name+".jsonl")
        path.write_text("".join(json.dumps(r,ensure_ascii=False)+"\n" for r in lst), encoding="utf8")
        original[name].update(sha256=digest(path), rows=len(lst))
        print(name,len(lst),Counter(r["kind"] for r in lst))
    (output/"split.json").write_text(json.dumps(original,indent=2),encoding="utf8")


if __name__=="__main__":
    cli=argparse.ArgumentParser()
    for k in ("root","previous","out"):
        cli.add_argument(k,type=Path)
    cli.add_argument("holdouts",type=Path,nargs="+")
    a=cli.parse_args()
    make(a.root,a.previous,a.out,a.holdouts)

