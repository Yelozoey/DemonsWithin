"""Derive the current switch pattern from actual earlier ground openers."""
from itertools import groupby
import re

READ = "可能换招，退步试探"
RETURN = "可能换招，退步反击"
GROUND = re.compile(r"地面命中可接(\d+)次，实接(\d+)次。")
RATE = re.compile(r"续招(?:至少占|不到)三分之二。")
PATTERN = re.compile(r"最近(\d+)次换流式前，都连续用原流式起手(\d+)次。当前流式已连续起手(\d+)次。")


def cadence(styles):
    """The still-open streak never votes for itself. A single overrun invalidates a forecast."""
    lengths=[sum(1 for _ in run) for _,run in groupby(styles)]
    if len(lengths)<4 or lengths[-1]>lengths[-2]:
        return 0,0
    count=0
    for n in reversed(lengths[:-1]):
        if n!=lengths[-2]:
            break
        count+=1
    return (count,lengths[-2]) if count>=3 else (0,0)


def statement(count,period):
    return f"你最近{count}次换流式前，都用同一流式连续起手{period}次。"


def fact(count,period):
    return f"最近{count}次换流式前，都连续用原流式起手{period}次。"


def verify_switches(portrait,rows,actions):
    if "switchExamples" not in portrait:
        return []
    issues=[]
    count,period=cadence(style for _,style in actions)
    offered=[r for r in portrait.get("statements",[]) if "次换流式前" in r]
    text=portrait.get("observation","")
    if ((portrait["switchExamples"],portrait.get("switchPeriod"))!=(count,period)
            or offered!=([statement(count,period)] if count else [])
            or text.count("次换流式前")!=int(count>0) or count and fact(count,period) not in text):
        issues.append("unsupported style changes in profile")
    for row in rows:
        mentions=row["observation"].count("次换流式前")
        choices=[o for o in row.get("options",[]) if o.get("reply") in (READ,RETURN)]
        rates=RATE.findall(row["observation"])
        dual=[o for o in choices if o["reply"]==RETURN]
        if rates or dual or "baitCounterAt" in row and choices:
            history=GROUND.findall(row["observation"])
            granted=len(history)==1 and int(history[0][0])>=3
            if (granted!=bool(dual) or bool(dual)!=bool(rates) or
                    dual and (len(choices)!=2 or choices[0]["reply"]!=READ or
                    len(dual)!=1 or dual[0].get("follow")!="punish_recovery") or
                    any(o.get("follow") for o in row.get("options",[]) if o.get("reply")!=RETURN)):
                issues.append(f"#{row['id']} unearned follow-up")
            if granted:
                seen,linked=map(int,history[0])
                expected="续招至少占三分之二。" if 3*linked>=2*seen else "续招不到三分之二。"
                if linked>seen or rates!=[expected] or GROUND.search(row["observation"])[0]+expected not in row["observation"]:
                    issues.append(f"#{row['id']} unsupported ratio")
        comparison=re.findall(r"这轮与之前一样长。|这轮比之前少\d+次。",row["observation"])
        if not mentions and not choices:
            if comparison:
                issues.append(f"#{row['id']} comparison without a measured pattern")
            continue
        earlier=[f for step,f in actions if step<=row["step"]]
        count,period=cadence(earlier)
        last=next((i for i,f in enumerate(reversed(earlier)) if f!=earlier[-1]),len(earlier))
        wanted=fact(count,period)+f"当前流式已连续起手{last}次。"
        if comparison or portrait.get("comparedSwitchCounts"):
            suffix="这轮与之前一样长。" if last==period else f"这轮比之前少{period-last}次。"
            if comparison!=[suffix] or wanted+suffix not in row["observation"] or "最近改用" in row["observation"]:
                issues.append(f"#{row['id']} incorrect streak difference")
        if (not count or mentions!=1 or wanted not in row["observation"] or
                any(o["evidence"]!=statement(count,period) or o["tactic"]!="bait_step" for o in choices)):
            issues.append(f"#{row['id']} invalid change prediction")
        if row["selection"].get("reply") in (READ,RETURN) and row["usedAt"] and any(
                row["step"]<step<row["usedAt"] for step,_ in actions):
            issues.append(f"#{row['id']} prediction used after another opener")
    return issues
