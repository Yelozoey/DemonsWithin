"""Make a frozen, round-separated supervision set from completed move reports.

The demonstrations come from script-controlled Unity fights (no user inputs).
The priorities here label examples, never choose actions in the game. Each
printed evaluation must separate observed decisions and counterfactual probes.
"""
from __future__ import annotations
from collections import Counter
from hashlib import sha256
from pathlib import Path
import argparse
import json
import re

TRAIN = ("bk21-burst bk21-pulse bk21-switch bk21-lift bk23-dive bk23-frames "
         "bl03-single bl03-foot bl03-dive bl04-teach bl04-pair bl09-left bl09-branch bl12-triple")
DEV = "bk24-heavy bk23-switch bk24-lift bl04-side bl12-left bl03-teach bk21-calm"
TEST = "bl12-branch bk24-change bk24-dive bl12-heavy bl04-solo bk23-walk"

BLOCK, DODGE = "连段压制，架防", "连段压制，侧闪"
CAREFUL, STRIDE = "节奏变了，诱攻试探", "停步进攻，步法复刻"
AIR, LIFT = "挑空追击，空连回敬", "惯用挑空，模仿"
LINK, COPY = "固定两招，连招复刻", "重复起手，模仿"
WALK, TRAP = "绕步找位，横移", "持续架防，延迟击"
PREDICT, COUNTER = "节奏固定，预判侧闪", "反复出手，收招反击"
LOW, HIGH = "对手地面连续攻击，我刚受到压制。", "防线快崩还在被打。"


DOUBLE = "同招两次都有两下接触。"
EXPOSED = ("上次闪开头一下，后一下挨打。", "上次挡住头一下，后一下挨打。",
           "上次两下都挨打。", "上次只有头一下挨打。")
PROTECTED = ("上次两下都挡住。", "上次两下都没被直接打中。")
DANGER = "架势接近破防。"
SWITCH = "可能换招，退步试探"
AFTER_STEP = "可能换招，退步反击"
GROUND = re.compile(r"地面命中可接(\d+)次，实接(\d+)次。")
PERIOD = re.compile(r"最近(\d+)次换流式前，都连续用原流式起手(\d+)次。当前流式已连续起手(\d+)次。")


def label(facts, options):
    # Priority is legibility and adaptation, not maximum damage. An ordinary
    # guard preserves the escape for a nearly depleted guard meter.
    if DOUBLE in facts and {BLOCK,DODGE}.issubset(options):
        # A step early in a repeated swing regularly loses its second hit.
        # Preserve the guard until near break. After a successful defense,
        # give the ordinary learned reply (or an interrupted copy) its turn.
        if DANGER in facts:
            return ("cooldown", BLOCK) if "闪避冷却还剩" in facts else ("escape", DODGE)
        if any(DOUBLE+result in facts for result in EXPOSED):
            return "cover", BLOCK
    if {BLOCK, DODGE}.issubset(options) and (HIGH in facts or LOW in facts):
        scarce = HIGH in facts or "架势已耗过半" in facts
        # A potentially good evasive read is unusable during cooldown.
        if "闪避冷却还剩" in facts:
            return "cooldown", BLOCK
        return ("escape", DODGE) if scarce else ("cover", BLOCK)
    if SWITCH in options:
        period=PERIOD.search(facts)
        if period and int(period[1])>=3 and int(period[2])==int(period[3])>0:
            record=GROUND.search(facts)
            if (AFTER_STEP in options and record and int(record[1])>=3
                    and 2*int(record[1]) <= 3*int(record[2]) <= 3*int(record[1])):
                return "forecast_return", AFTER_STEP
            return "forecast_swap", SWITCH
    if CAREFUL in options and "上次被骗" in facts:
        return "reassess", CAREFUL
    if COUNTER in options and ("连续模仿至少两次" in facts or "最近一次没打中" in facts or
                               "最近两次都被对手第二招打断" in facts):
        return "change", COUNTER
    if STRIDE in options and "习惯" in facts and "毫秒" in facts:
        return "stride", STRIDE
    if AIR in options and ("接空连" in facts or "空连后" in facts):
        return "pursuit", AIR
    if LINK in options and "同样第二招" in facts:
        return "pair", LINK
    if TRAP in options and "对手架防" in facts:
        return "delay", TRAP
    if LIFT in options and "挑空重复" in facts:
        return "lift", LIFT
    if COPY in options and "起手重复" in facts:
        return "opener", COPY
    if WALK in options and "对手绕步" in facts:
        return "orbit", WALK
    return None


def contrast(text, choices, tag):
    # The same set of valid strings on both sides prevents recognition by
    # menu presence alone. Counterfactuals are never counted as live fights.
    if tag in ("cover", "escape"):
        yield text.replace(LOW, HIGH) if tag == "cover" else text.replace(HIGH, LOW), choices
    if tag == "reassess":
        yield text.replace("上次被骗。", ""), choices
    if tag in ("pair", "opener", "lift") and "上次被骗" not in text and CAREFUL not in choices:
        both = choices + [CAREFUL]
        yield text, both
        yield text.replace("答案：", "上次被骗。答案："), both
    if tag == "stride" and LINK in choices:
        raw = re.sub("对手习惯[^。]+。上次停[0-9]+毫秒，打出[0-9]+段。", "", text)
        if raw != text:
            yield raw.replace("答案：", "常接同样第二招。答案："), choices
    if tag == "pursuit" and LIFT in choices:
        raw = re.sub("挑空可追[0-9]+次，实追[0-9]+次，下砸[0-9]+次。", "", text)
        raw = raw.replace("空连后下砸。", "").replace("接空连。", "")
        if raw != text and "空连第" not in raw and "下砸" not in raw:
            yield raw, choices


def portrait(p):
    options = p.get("statements", [])
    if len(options) < 2 or p.get("openers", 0) < 3:
        return None
    for marker in ("次换流式前", "换了流式", "前三次都在", "毫秒", "后出招", "下砸", "能追", "接了空连", "命中能续招",
                   "第二招前被我反打", "至少出了三招", "偏爱"):
        for option in options:
            if marker in option:
                return "portrait", option


def examples(source, report, system):
    """Real move prompts keep every original observation, including mistakes."""
    def row(i, step, kind, prompt, facts, allowed, expected):
        focus, target = expected
        return dict(source=source, move=i, step=step, kind=kind, focus=focus,
                    instruction=prompt, facts=facts, choices=allowed, target=target)
    for r in report["moves"]:
        opts = [o["reply"] for o in r["options"]]
        text = r["observation"]
        if len(set(opts)) != len(opts) or not r.get("answer", {}).get("complete"):
            continue
        expected = label(text, opts)
        if not expected:
            continue
        yield row(r["id"], r["step"], "observed", system, text, opts, expected)
        for changed, allowed in contrast(text, opts, expected[0]):
            target = label(changed, allowed)
            if target:
                yield row(r["id"], r["step"], "counterfactual", system, changed, allowed, target)
    p = report.get("portrait", {})
    desc = portrait(p)
    if desc:
        yield row(0, 0, "portrait", p["instruction"], p["observation"], p["statements"], desc)


def identity(row):
    # Exact observations stay in a single split even if the action menu differs.
    return sha256((row["instruction"] + "\n" + row["facts"]).encode()).hexdigest()


def digest(p):
    value = sha256()
    with p.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024*1024), b""):
            value.update(chunk)
    return value.hexdigest()


def make(root, target):
    target.mkdir(parents=True, exist_ok=False)
    def path(name):
        files = list((root / name / "match" / "MoveReports").glob("*.json"))
        if len(files) != 1:
            raise ValueError(name)
        return files[0]
    system = json.loads(path("bl12-triple").read_text(encoding="utf-8-sig"))["instruction"]
    sources, seen, manifest = set(), set(), {}
    for split, names in [("train", TRAIN), ("dev", DEV), ("test", TEST)]:
        count, skipped = Counter(), 0
        files = {}
        rows = []
        for name in names.split():
            p = path(name)
            fhash = digest(p)
            assert fhash not in sources and name not in sources
            sources.update([name, fhash])
            files[name] = fhash
            a = json.loads(p.read_text(encoding="utf-8-sig"))
            raw = list(examples(name, a, system))
            for r in sorted(raw, key=lambda x: x["kind"] == "counterfactual"):
                fingerprint = identity(r)
                if fingerprint in seen:
                    skipped += 1
                    continue
                seen.add(fingerprint)
                assert r["target"] in r["choices"]
                rows.append(dict(id=len(rows)+1, **r))
                count[r["kind"], r["focus"]] += 1
        out = target / (split + ".jsonl")
        out.write_text("".join(json.dumps(x, ensure_ascii=False) + "\n" for x in rows), encoding="utf8")
        manifest[split] = dict(files=files, rows=len(rows), excluded=skipped, sha256=digest(out))
        print(split, len(files), len(rows), skipped, dict(Counter(x["kind"] for x in rows)), flush=True)
    (target / "split.json").write_text(json.dumps(manifest, indent=2), encoding="utf8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("reports", type=Path)
    parser.add_argument("dataset", type=Path)
    args = parser.parse_args()
    make(args.reports, args.dataset)

