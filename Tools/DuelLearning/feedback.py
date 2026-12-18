"""Round 2. Learn from the first adapter's in-game failures without using the final test bouts."""
from __future__ import annotations

import argparse
import csv
from collections import Counter
import json
from pathlib import Path
import random
import re

from corpus import (TRAIN, DEV, HIGH, LOW, CAREFUL, STRIDE, COUNTER, AIR,
                    label, digest, examples, identity, portrait)
from worker import load

COPIES = {"echo_pair", "echo_sequence", "mirror_opener", "guard_echo"}
ONCE = "我刚模仿一次"
TWICE = "我已连续模仿至少两次"
HIT, FAILED = "，最近一次打中了。", "，最近一次没打中。"


def recent(rows, step, since):
    """Match DuelMoveReport.RecentCopies, suppressing results at/after the cutoff."""
    owner = attempts = 0
    landed = False
    for r in reversed(rows):
        if r["step"] < since or step-r["step"] > 500:
            break
        if r["player"] or not r["attack"] or r["step"] >= step:
            continue
        key = r.get("parentPlan") or r.get("originPlan", 0)
        if not 0 < key < r["id"]:
            break
        old = rows[key-1]
        if old["step"] < since or not 0 < old.get("usedAt",0) < step or old.get("used") not in COPIES:
            break
        if not 0 < r.get("resolvedAt",0) < step:
            return ""
        if owner != key:
            if attempts == 2:
                break
            attempts += 1
            owner = key
        if attempts == 1 and r.get("damage",0) > 0:
            landed = True
    return ((ONCE if attempts == 1 else TWICE) + (HIT if landed else FAILED)) if attempts else ""


def inject(facts, extra):
    # Match the order of facts used by the native game.
    pos = re.search(r"上次被骗。|对手习惯|对手地面连续攻击|防线快崩|我打空后|答案：",facts)
    if not pos:
        raise ValueError(facts)
    return facts[:pos.start()] + extra + facts[pos.start():]


def prefix_switches(duel):
    last = None
    switches = []
    for p in duel["playerStarts"]:
        form = p["form"]
        if p["segment"] != 1 or not form:
            continue
        if last is not None and last != form:
            switches.append(p["step"])
        last = form
    return switches


def at(switches, step):
    return max((s for s in switches if s <= step),default=0)


def augmented(rows, switches, data, allow_controls=True):
    rng = random.Random(1216)
    for r in data:
        if r["kind"] != "observed" or COUNTER not in r["choices"]:
            continue
        opts, text = r["choices"], r["facts"]
        if ONCE in text or TWICE in text:
            continue
        summary = recent(rows[:r["move"]-1],r["step"],at(switches,r["step"]))
        if summary:
            facts = inject(text,summary)
            focus, answer = label(facts,opts)
            yield dict(r,kind="reconstructed",facts=facts,focus=focus,target=answer)
        if not allow_controls or r["focus"] not in ("opener","lift","pursuit","pair","stride"):
            continue
        if rng.random() < .26:
            # Identical opportunities. A successful first copy and an
            # unsuccessful or repetitive copy need different next steps.
            for phrase in (ONCE+HIT,rng.choice([ONCE+FAILED,TWICE+HIT,TWICE+FAILED])):
                facts = inject(text,phrase)
                focus, target = label(facts,opts)
                yield dict(r,kind="counterfactual",facts=facts,focus=focus,target=target)
        if r["focus"] in ("stride","pursuit") and CAREFUL not in opts and rng.random() < .47:
            for fooled in [False,True]:
                facts = inject(text,"上次被骗。") if fooled else text
                permitted = opts+[CAREFUL]
                focus, target = label(facts,permitted)
                yield dict(r,kind="counterfactual",facts=facts,choices=permitted,focus=focus,target=target)


def pressure_examples(folder, rows, subset):
    prior = folder/"frames.csv"
    if not prior.is_file():
        return
    with prior.open(encoding="utf-8-sig") as fp:
        frames = {int(r["step"]):r for r in csv.DictReader(fp)}
    rng = random.Random(9845)
    for r in subset:
        if r["kind"]!="observed" or r["focus"] not in ("cover","escape"):
            continue
        raw = r["facts"]
        if "闪避冷却" in raw:
            continue
        def view(spent, delay, source):
            prefix = "架势已耗过半" if spent >= 50 else "架势未耗过半"
            when = f"闪避冷却还剩{delay}毫秒" if delay else "闪避冷却已结束"
            detail = f"{prefix}，{spent}%。{when}。" + (HIGH if spent>=72 else LOW)
            text = raw.replace(LOW,detail) if LOW in raw else raw.replace(HIGH,detail)
            focus, goal = label(text,r["choices"])
            return dict(r,kind=source,facts=text,focus=focus,target=goal)
        # For older reports use the last PRECEDING sample only. Do not leak
        # posture after contact from the current frame into reconstructed data.
        step = r["step"]
        frame = frames.get(step-1) or frames.get(step-2)
        if frame and "dPosture" in frame:
            last_dodge = max((x["step"] for x in rows if not x["player"] and x["step"]<step
                              and x["action"]=="闪避"),default=-1000)
            wait = max(0,950-20*(step-last_dodge))
            spent = round(float(frame["dPosture"]))
            if (spent>=72)==(HIGH in raw):
                yield view(spent,wait,"reconstructed")
        low, medium, high = rng.randrange(8,49), rng.randrange(50,72), rng.randrange(72,97)
        for spent, wait in [(low,0),(medium,0),(high,0),(medium,rng.randrange(1,48)*20+10),
                            (high,rng.randrange(1,48)*20+10)]:
            yield view(spent,wait,"counterfactual")


def profile_probes(system):
    # Controlled arithmetic examples, explicitly separated from real players.
    # The former model often chose overall majority or range over a clear
    # change of style, and generic strings over a repeated aerial pursuit.
    names = ["拳势", "弹踢", "旋踢", "扫踢"]
    for i, first in enumerate(names):
        for j in range(3):
            n = 6+2*j+i
            second = names[(i+j+1)%4]
            same = 2+j%2
            dominant = n-same
            basic = [f"你偏爱{first}，{n}次起手里用了{dominant}次。",f"你多在近身起手，{n-1}次不到1.65米。"]
            desc = f"起手 {n} 次，其中{first} {dominant} 次。起手低于 1.65 米 {n-1} 次，超过 2.4 米 0 次。"
            variant = f"更换起手流式 1 次，最后连续 {same} 次用{second}。"
            yield desc+variant, [f"你换了流式，最后{same}次都用{second}起手。"]+basic
            # Similar play without the late switch is a negative control.
            yield desc.replace(f"其中{first} {dominant} 次", f"其中{first} {n} 次"), [
                f"你偏爱{first}，{n}次起手里用了{n}次。", basic[1]]
            air = n-2
            yield desc+f"接第二招 {air} 次，打到第三招 {air} 次。尝试挑空 {n} 次，能追击 {air} 次，接空连 {air} 次，空连后下砸 0 次。", [
                f"挑空后能追的{air}次，你全接了空连。", f"你常连着打，{air}套至少出了三招。", basic[1]]
            yield desc+f"接第二招 {air} 次，打到第三招 {air} 次。尝试挑空 {n} 次，能追击 {air} 次，接空连 {air} 次，空连后下砸 {air-1} 次。", [
                f"你的{air}套空连里，{air-1}套用下砸收尾。",f"挑空后能追的{air}次，你全接了空连。",
                f"你常连着打，{air}套至少出了三招。"]
            yield desc+f"接第二招 {air} 次，打到第三招 {air} 次。尝试挑空 {n} 次，接空连 {air} 次。", [
                f"你挑空{n}次，有{air}次接了空连。", f"你常连着打，{air}套至少出了三招。", basic[1]]


def make(source, prior, target, extra):
    # Hash only test inputs for decontamination. Never take test labels,
    # outcomes, scores or hidden states into the training or selection loop.
    target.mkdir(parents=True, exist_ok=False)
    manifest = json.loads((prior/"split.json").read_text(encoding="utf8"))
    locked = set(manifest["test"]["files"])
    frozen = {identity(r) for r in load(prior/"test.jsonl")}
    all_rows = {}
    for part in ("train","dev"):
        old = load(prior/(part+".jsonl"))
        all_rows[part] = list(old)
        old_keys = {identity(r) for r in old}
        if frozen.intersection(old_keys):
            raise ValueError("leaked original prompt")
        frozen.update(old_keys)
    for part in ("train","dev"):
        out = all_rows[part]
        names = list(manifest[part]["files"])
        registered = manifest[part]["files"]
        if part == "train":
            if set(extra)&(locked|set(names)|set(manifest["dev"]["files"])):
                raise ValueError("round leakage")
            names += extra
        system = next(r["instruction"] for r in out if r["kind"]=="observed")
        def add(r):
            key = identity(r)
            if key not in frozen:
                out.append(dict(r,id=len(out)+1))
                frozen.add(key)
        for name in names:
            folder = source/name/"match"
            path, = list((folder/"MoveReports").glob("*.json"))
            report = json.loads(path.read_text(encoding="utf-8-sig"))
            if name in extra:
                registered[name]=digest(path)
                for r in examples(name,report,system):
                    add(r)
            elif digest(path) != registered[name]:
                raise ValueError("source report changed")
            raw = json.loads((folder/"round.json").read_text(encoding="utf-8-sig"))
            subset = [r for r in out if r["source"]==name]
            for row in augmented(report["moves"], prefix_switches(raw), subset):
                add(row)
            for row in pressure_examples(folder,report["moves"],subset):
                add(row)
        if part == "train":
            prompt = next(r["instruction"] for r in out if r["kind"]=="portrait")
            for i,(facts,choices) in enumerate(profile_probes(prompt)):
                add(dict(source="profile-contrast",move=i+1,step=0,kind="style_control",focus="portrait",
                         instruction=prompt,facts=facts,choices=choices,target=choices[0]))
        p = target/(part+".jsonl")
        p.write_text("".join(json.dumps(r,ensure_ascii=False)+"\n" for r in out), encoding="utf8")
        manifest[part].update(sha256=digest(p), rows=len(out))
        print(part, len(out), Counter(r["kind"] for r in out))
    (target/"split.json").write_text(json.dumps(manifest,indent=2), encoding="utf8")


if __name__ == "__main__":
    ap=argparse.ArgumentParser()
    for key in ("reports","prior","dataset"):
        ap.add_argument(key,type=Path)
    ap.add_argument("--extra",nargs="+",default=["bp01-r4-rapid","bp01-r4-left"])
    a=ap.parse_args()
    make(a.reports,a.prior,a.dataset,a.extra)

