"""Review multi-contact attacks against actual strike and model event logs.

No engine or model imports. Unmodified legacy records are still measurable.
"""
from collections import Counter

CONTACT = ("Hit", "Guarded", "Dodged")
DEFENSE = ("cover_string", "leave_string")


def contacts(rows, strikes):
    attacks = [m for m in rows if m["player"] and m["attack"]]
    per_action = {m["id"]: [] for m in attacks}
    index = -1
    last = -1
    for strike in strikes:
        if strike["attacker"] != "Player":
            continue
        step = strike["step"]
        if step <= last:
            raise ValueError("Duplicate or unordered player contact")
        last = step
        while index + 1 < len(attacks) and attacks[index+1]["step"] <= step:
            index += 1
        if index < 0 or attacks[index]["asset"] != strike["clip"]:
            raise ValueError("Player attack and contact disagree at " + str(step))
        if strike["result"] in CONTACT:
            per_action[attacks[index]["id"]].append(strike)
    return per_action


EVIDENCE = "同招两次都有两下接触。"


def last_result(first, second):
    if second == "Hit":
        return {"Hit":"上次两下都挨打。", "Dodged":"上次闪开头一下，后一下挨打。",
                "Guarded":"上次挡住头一下，后一下挨打。"}[first]
    if first == "Hit":
        return "上次只有头一下挨打。"
    if first == second == "Guarded":
        return "上次两下都挡住。"
    return "上次两下都没被直接打中。"


def guard_after_loss(rows, index, stream, dt):
    """Check the single completed example used *after* a successful block."""
    row = rows[index]
    ref, begin, end = (row.get(k, 0) for k in ("repeatGuardSource", "repeatGuardFrom", "repeatGuardLast"))
    if not (ref or begin or end):
        return True
    current = stream.get(index + 1, [])
    if not (0 < ref <= index and current and current[0]["result"] == "Guarded"
            and row["player"] and row["attack"] and row["segment"] >= 2 and row["asset"]
            and not row.get("expectedGap") and not row.get("guardReadFrom")
            and row.get("defenseBasis") == "string" and row["selection"]["tactic"] == "cover_string"
            and row.get("used") == "cover_string" and row["step"] < row.get("defenseSeen", 0)
            and row["defenseSeen"] == row["usedAt"] <= current[0]["step"]
            and row.get("postureAtDefense", 1) < .72 and begin == current[0]["step"] + 1
            and begin <= end and (len(current) == 1 or end <= current[1]["step"])):
        return False
    prior = rows[ref - 1]
    contacts = stream.get(ref, [])
    if not (len(contacts) == 2 and prior["player"] and prior["attack"]
            and prior["asset"] == row["asset"] and prior["segment"] == row["segment"]
            and prior["actorVersion"] != row["actorVersion"]
            and prior["openingNumber"] < row["openingNumber"]
            and prior["step"] <= contacts[0]["step"] < contacts[1]["step"] < row["step"]
            and (row["step"] - prior["step"]) * dt <= 24.001
            and contacts[0]["result"] in ("Guarded", "Dodged")
            and contacts[1]["result"] == "Hit" and contacts[1]["lost"] > 0):
        return False
    gap = contacts[1]["step"] - contacts[0]["step"]
    first = contacts[0]["step"] - prior["step"]
    return (.079 <= gap * dt <= .361 and end - current[0]["step"] <= gap
            and abs(current[0]["step"] - row["step"] - first) * dt <= .061
            and not any(stream.get(j) and rows[j-1]["asset"] == row["asset"]
                        and rows[j-1]["segment"] == row["segment"] for j in range(ref+1, index+1)))


def verify_impacts(rows, match):
    """Check time ordering against the separate combat stream, not the final verdict."""
    if not rows or "impacts" not in rows[0]:
        return []
    errors = []
    try:
        stream = contacts(rows, match["strikes"])
    except (ValueError, KeyError) as exc:
        return ["contact trace: " + str(exc)]
    dt = match.get("fixedStepSeconds", .02)
    for i, m in enumerate(rows):
        punches = stream.get(i+1, [])
        if m.get("impacts") != len(punches):
            errors.append(f"#{i+1} incorrect contact count")
        for j, name in enumerate(("first","second")):
            event = punches[j] if j < len(punches) else {}
            if ((m.get(name+"Impact"),m.get(name+"Result") or "",m.get(name+"Damage")) !=
                (event.get("step",0),event.get("result",""),event.get("lost",0))):
                errors.append(f"#{i+1} incorrect {name} impact")
        older, recent, expected = (m.get(k, 0) for k in ("priorImpact","latestImpact","expectedGap"))
        text=m.get("observation","")
        named=EVIDENCE in text
        if named and (not expected or m.get("segment")!=1 or text.count(EVIDENCE)!=1):
            errors.append(f"#{i+1} no matching double-contact evidence")
        if older or recent or expected:
            if not (0 < older < recent <= i and m["attack"] and m["player"]):
                errors.append(f"#{i+1} invalid impact references")
                continue
            left, right = rows[older-1],rows[recent-1]
            l,r = stream.get(older,[]),stream.get(recent,[])
            if not (len(l)==len(r)==2 and left["asset"]==right["asset"]==m["asset"]
                    and left["segment"]==right["segment"]==m["segment"]
                    and left["actorVersion"]!=right["actorVersion"]
                    and left["openingNumber"] < right["openingNumber"]
                    and left["step"] <= l[0]["step"] < l[1]["step"] < right["step"]
                    and right["step"] <= r[0]["step"] < r[1]["step"] < m["step"]
                    and (m["step"]-left["step"]) * dt <= 24.001):
                errors.append(f"#{i+1} invalid impact history")
                continue
            # A newer single touch makes the older pattern unsafe. A start
            # interrupted before first contact does not show a different beat.
            if any(j!=recent and stream.get(j) and rows[j-1]["asset"]==m["asset"]
                   and rows[j-1]["segment"]==m["segment"] for j in range(older+1,i+1)):
                errors.append(f"#{i+1} stale contact history")
            if named:
                description=last_result(*(v["result"] for v in r))
                offered={item["tactic"] for item in m.get("options",[])}
                if EVIDENCE+description not in text or not set(DEFENSE).issubset(offered):
                    errors.append(f"#{i+1} double-contact description or options disagree")
            x,y = (v[1]["step"]-v[0]["step"] for v in (l,r))
            if (abs(x-y)*dt > .061 or min(x,y)*dt < .079 or max(x,y)*dt > .361
                    or expected != (x+y+1)//2):
                errors.append(f"#{i+1} unsupported impact interval")
        begin,end = m.get("guardReadFrom",0),m.get("guardReadLast",0)
        if begin or end:
            if not (expected>0 and punches and punches[0]["result"]=="Guarded" and
                    punches[0]["step"] < begin <= end and
                    (end-punches[0]["step"]-expected)*dt <= .041 and
                    (len(punches)<2 or end <= punches[1]["step"])):
                errors.append(f"#{i+1} invalid guard continuation")
        if not guard_after_loss(rows, i, stream, dt):
            errors.append(f"#{i+1} cannot verify prior loss or continued block")
        seen = m.get("defenseSeen",0)
        prep = m.get("prepareAt",0)
        if prep:
            delay=m.get("prepareDelayMs",0)
            if not (named and recent>0 and not seen and m["segment"]==1 and
                    [v["result"] for v in stream[recent]]==["Guarded","Guarded"] and
                    m["step"]<m["receivedAt"]<=prep and delay>=155 and
                    (prep-m["step"])*dt*1000+.6>=delay and
                    (not punches or prep<=punches[0]["step"]) and
                    m["selection"]["tactic"] in ("echo_pair","mirror_opener","punish_recovery") and
                    (not m["usedAt"] or m["usedAt"]>prep) and
                    any(e["step"]==prep and e["move"]=="guard" and e["source"]=="Local"
                        and not e["planId"] for e in match.get("opponentBehaviors",[]))):
                errors.append(f"#{i+1} unsupported cover before a reply")
        if m.get("wideDefense"):
            if not (seen and expected and m["selection"]["tactic"]=="leave_string" and
                    m.get("postureAtDefense",0)>=.71999 and m["usedAt"]==seen and
                    any(e["step"]==seen and e["move"]=="dodge" and e["planId"]==i+1 and
                        e["source"]=="LLM" for e in match.get("opponentBehaviors",[]))):
                errors.append(f"#{i+1} unsupported wide step")
        if not seen:
            continue
        if not (m["player"] and m["attack"] and m["selection"]["tactic"] in DEFENSE
                and m["actorVersion"]==m.get("defenseVersion")
                and m["step"] < m["receivedAt"] <= m["appliedAt"] <= seen
                and m.get("defenseDelayMs",0) >= 155 and
                (seen-m["step"])*dt*1000+.6 >= m["defenseDelayMs"]
                and (not punches or seen <= punches[0]["step"])
                and (not m["usedAt"] or m["usedAt"]==seen)):
            errors.append(f"#{i+1} defense before recognition or wrong move")
        if m.get("defenseBasis")=="string":
            prior=m.get("defensePrior",0)
            if not (m["segment"]>1 and 0 < prior < m["step"] and (m["step"]-prior)*dt<=.751
                    and any(s["step"]==prior and s["attacker"]=="Player" and
                            s["result"] in ("Hit","Guarded") for s in match["strikes"])):
                errors.append(f"#{i+1} no prior pressure")
        elif m.get("defenseBasis")!="repeat" or not named or not expected or m.get("defensePrior",0):
            errors.append(f"#{i+1} no visible defense cue")
    return errors


def details(tag, rows, match):
    events = contacts(rows,match["strikes"])
    stats = Counter()
    output = []
    for i, row in enumerate(rows):
        if not row["player"] or not row["attack"]:
            continue
        chain = events[row["id"]]
        selected = row["selection"]["tactic"]
        live = row.get("defenseSeen") and row["usedAt"]==row["defenseSeen"]
        first, last = (chain[0]["step"],chain[-1]["step"]) if chain else (0,0)
        middle = next((m for m in rows[i+1:] if not m["player"] and m["attack"]
                       and first < m["step"] <= last),None)
        results = [v["result"] for v in chain]
        loss = sum(v["lost"] for v in chain[1:] if v["result"]=="Hit")
        if len(chain)>1:
            stats["multi"]+=1
            if results[0] in ("Guarded","Dodged"):
                branch = "guard" if results[0]=="Guarded" else "dodge"
                stats[branch]+=1
                stats[branch+"Hit"]+=int("Hit" in results[1:])
                stats[branch+"Loss"]+=loss
                stats["between"]+=int(middle is not None)
                stats["broken"]+=int(bool(middle and middle.get("interruptedBy")==row["id"]))
        if row.get("expectedGap"):
            stats["recognized"]+=1
        if EVIDENCE in row.get("observation",""):
            stats["inPrompt"]+=1
            stats["choseGuard"]+=int(selected=="cover_string")
            stats["choseEscape"]+=int(selected=="leave_string")
            stats["choseOther"]+=int(selected not in DEFENSE)
            if live:
                stats["actedOnRepeat"]+=1
                stats["defendedRepeat"]+=int(bool(chain) and "Hit" not in results)
        if row.get("prepareAt"):
            stats["prepared"]+=1
            stats["preparedClean"]+=int(bool(chain) and "Hit" not in results)
            stats["answered"]+=int(row["usedAt"]>0)
            stats["answeredHit"]+=int(row.get("linkedDamage",0)>0)
            stats["answeredDamage"]+=row.get("linkedDamage",0)
        if row.get("wideDefense"):
            stats["wide"]+=1
            stats["wideHit"]+=int("Hit" in results)
        if row.get("repeatGuardSource"):
            stats["repeatHeld"] += 1
            stats["repeatNoSecond"] += int(len(results) < 2)
            stats["repeatStopped"] += int(len(results) >= 2 and results[1] == "Guarded")
            stats["repeatHit"] += int("Hit" in results[1:])
        if row.get("guardReadFrom"):
            stats["kept"]+=1
            stats["keptGuarded"]+=int(len(results)>1 and results[1]=="Guarded")
        if live:
            stats["visible"]+=1
            stats["withContact"]+=int(bool(chain))
            stats["allStopped"]+=int(bool(chain) and set(results)<={"Guarded","Dodged"})
            stats["gotHit"]+=int("Hit" in results)
        output.append(dict(round=tag,move=row["id"],start=row["step"],action=row["action"],
                           segment=row["segment"],first=first,last=last,span=last-first,
                           contacts=len(chain),results="/".join(results),laterHitLoss=loss,
                           attempted=middle["id"] if middle else 0,
                           broken=int(bool(middle and middle.get("interruptedBy")==row["id"])),
                           earlier=row.get("priorImpact",0),recent=row.get("latestImpact",0),
                           history=int(EVIDENCE in row.get("observation","")),
                           prepared=row.get("prepareAt",0),wide=int(row.get("wideDefense",False)),
                           posture=row.get("postureAtDefense",0),damage=row.get("linkedDamage",0),
                           decision=selected,received=row["receivedAt"],adopted=row["appliedAt"],
                           used=row["usedAt"],visible=row.get("defenseSeen",0),delay=row.get("defenseDelayMs",0),
                           basis=row.get("defenseBasis",""),expected=row.get("expectedGap",0),
                           kept=row.get("guardReadFrom",0),released=row.get("guardReadLast",0),
                           repeatSource=row.get("repeatGuardSource",0),repeatBegin=row.get("repeatGuardFrom",0),
                           repeatEnd=row.get("repeatGuardLast",0)))
    return output, stats


def main():
    import argparse
    import csv
    import json
    from pathlib import Path
    from duel_move_review import read_json, verify
    parser=argparse.ArgumentParser()
    parser.add_argument("output",type=Path)
    parser.add_argument("bouts",nargs="+",type=Path)
    args=parser.parse_args()
    out,counts,ids=[],{},set()
    for trial in args.bouts:
        folder=trial/"match" if (trial/"match").is_dir() else trial
        source,=(folder/"MoveReports").glob("*.json")
        report=read_json(source)
        match=read_json(folder/"round.json")
        s,e=verify(report,match)
        if e or report["reportId"] in ids or any(match.get(k) for k in
                ("droppedStrikes","droppedModelEvents","droppedPlayerStarts","droppedOpponentBehaviors")):
            raise ValueError((trial.name,e or "duplicate or incomplete recording"))
        ids.add(report["reportId"])
        data,stats=details(trial.name,report["moves"],match)
        out.extend(data)
        counts[trial.name]=stats
        print(trial.name,dict(stats))
    if not out:
        raise ValueError("No attacks in any match")
    counts["ALL"]=sum(counts.values(),Counter())
    print("ALL",dict(counts["ALL"]))
    with args.output.open("w",newline="",encoding="utf-8-sig") as file:
        writer=csv.DictWriter(file,fieldnames=list(out[0]))
        writer.writeheader()
        writer.writerows(out)
    args.output.with_suffix(".json").write_text(json.dumps(counts,indent=2),encoding="utf8")


if __name__=="__main__":
    main()
