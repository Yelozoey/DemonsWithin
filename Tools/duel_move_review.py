"""Check real model responses against independent combat events, including late completions."""
import argparse
import collections
import csv
import json
import math
import sys
from pathlib import Path


def read_json(path):
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def percentile(values, fraction):
    return sorted(values)[math.ceil(len(values) * fraction) - 1] if values else 0


def verify_pair_feedback(rows, match):
    """Every claim about an interrupted copy needs a real, earlier second hit."""
    errors = []
    if not rows:
        return errors
    markers = ("对手用第二招打断了我","最近两次都被对手第二招打断")
    openers = [p for p in match.get("playerStarts", []) if p.get("segment")==1 and
               p.get("form") in ("Fist","Snap Kick","Spin Kick","Sweep Kick")]
    gaps = {r["step"]:r.get("distanceCm") for r in rows if r["player"] and r["attack"]}
    starts = {r["step"]:r for r in match.get("playerStarts",[])}
    for i,r in enumerate(rows):
        if r.get("pairWaitFrom"):
            first, last = r["pairWaitFrom"],r["pairWaitLast"]
            older, a, b = r["pairPrevious"],r["pairExampleStart"],r["pairExampleEnd"]
            expected = r["step"] + b - a
            if not (0<older<a<b<r["step"] and r["attack"] and r["player"] and r["segment"]==1
                    and starts.get(older,{}).get("segment")==2 and starts.get(a,{}).get("segment")==1
                    and starts.get(b,{}).get("segment")==2 and starts[older]["clip"]==starts[b]["clip"]
                    and starts[a]["clip"]==r["asset"] and r["selection"]["tactic"]=="echo_pair"
                    and 0<r["appliedAt"]<=first and r["step"]<=r["resolvedAt"]<first
                    and r["strike"] in ("Hit","Guarded") and expected-5<=first<=last<=expected+15
                    and (not r["usedAt"] or r["usedAt"]>last)
                    and any(s["attacker"]=="Player" and s["step"]==r["resolvedAt"] and
                            s["clip"]==r["asset"] and s["result"]==r["strike"] for s in match.get("strikes",[]))):
                errors.append(f"#{i+1} invalid learned beat")
        key = r.get("pairBreak",0)
        earlier = r.get("priorBreak",0)
        proof = r.get("counterProof",0)
        if bool(proof) != ("改等收招反击后打中了" in r.get("observation","")):
            errors.append(f"#{i+1} untracked counter claim")
        if proof:
            if not (0 < earlier < key < proof <= i):
                errors.append(f"#{i+1} invalid counter reference")
                continue
            counter = rows[proof-1]
            pid = counter.get("originPlan",0)
            decision = rows[pid-1] if key < pid < proof else {}
            if not (decision.get("used")=="punish_recovery" and decision.get("usedAt")==counter["step"]
                    and decision.get("pairBreak")==key and decision.get("priorBreak")==earlier
                    and decision["step"] > rows[key-1]["resolvedAt"]
                    and counter["attack"] and not counter["player"] and not counter.get("parentPlan")
                    and counter.get("strike")=="Hit" and counter["damage"]>0
                    and counter["step"] <= counter["resolvedAt"] < r["step"] <= counter["resolvedAt"]+700
                    and counter["voluntaryStops"]==r["voluntaryStops"]
                    and rows[key-1]["openingNumber"] <= counter["openingNumber"] <= r["openingNumber"]
                    and r["openingNumber"] - counter["openingNumber"] <= 3
                    and counter["openingNumber"] == sum(p["step"]<=counter["step"] for p in openers)
                    and any(s["attacker"]=="Demon" and s["step"]==counter["resolvedAt"] and
                            s["clip"]==counter["asset"] and s["result"]=="Hit" and s["lost"]==counter["damage"]
                            for s in match.get("strikes",[]))):
                errors.append(f"#{i+1} no verified counter hit")
                continue
        if bool(earlier)!=(markers[1] in r.get("observation","")):
            errors.append(f"#{i+1} untracked repeat failure")
        if bool(key)!=any(marker in r.get("observation","") for marker in markers):
            errors.append(f"#{i+1} untracked interruption claim")
        breaker = r.get("interruptedBy",0)
        if breaker:
            if not (1 <= breaker <= len(rows)):
                errors.append(f"#{i+1} missing interrupter")
                continue
            source=rows[breaker-1]
            if not (r["attack"] and not r["player"] and source["player"] and source["attack"]
                    and r["step"] <= r["resolvedAt"]
                    and r["strike"]=="Interrupted" and source["step"]<=r["resolvedAt"] and not r["damage"]
                    and any(s["attacker"]=="Player" and s["step"]==r["resolvedAt"] and s["clip"]==source["asset"]
                            and s["result"]=="Hit" and s["lost"]>0 for s in match.get("strikes",[]))):
                errors.append(f"#{i+1} no hit at interruption")
        if not key:
            continue
        if not 0<key<=i:
            errors.append(f"#{i+1} invalid interruption reference")
            continue
        copy = rows[key-1]
        hit, owner = copy.get("interruptedBy",0), copy["originPlan"]
        if not (0<hit<=i and 0<owner<key and rows[hit-1]["segment"]==2 and copy.get("segment")==1 and
                copy["step"] <= copy["resolvedAt"] < r["step"] <= copy["step"]+(2100 if proof else 1400 if earlier else 700) and
                copy.get("voluntaryStops")==r.get("voluntaryStops") and
                rows[owner-1]["used"]=="echo_pair" and rows[owner-1]["usedAt"]==copy["step"]):
            errors.append(f"#{i+1} unsupported interruption evidence")
            continue
        first = sum(p["step"]<=copy["step"] for p in openers)
        last = sum(p["step"]<=r["step"] for p in openers)
        if (not first or copy["openingNumber"]!=first or r["openingNumber"]!=last or
            rows[hit-1]["openingNumber"]!=first or last-first>(8 if proof else 5 if earlier else 2)):
            errors.append(f"#{i+1} expired interruption evidence")
            continue
        if earlier:
            if not (0<earlier<key):
                errors.append(f"#{i+1} invalid earlier interruption")
                continue
            old=rows[earlier-1]
            old_hit, old_plan=old.get("interruptedBy",0),old.get("originPlan",0)
            begin=sum(p["step"]<=old["step"] for p in openers)
            if not (0<old_plan<earlier and 0<old_hit<key and old.get("strike")=="Interrupted"
                    and old.get("segment")==1 and rows[old_hit-1]["openingNumber"]==begin
                    and old.get("asset")==copy.get("asset") and rows[old_hit-1]["segment"]==2
                    and rows[old_hit-1]["asset"]==rows[hit-1]["asset"] and rows[old_plan-1]["used"]=="echo_pair"
                    and rows[old_plan-1]["usedAt"]==old["step"] and old["voluntaryStops"]==r["voluntaryStops"]
                    and old["step"]<=old["resolvedAt"]<copy["step"] and r["step"]-old["step"]<=(3500 if proof else 2100)
                    and 0<begin==old["openingNumber"]<first and last-begin<=(12 if proof else 8)):
                errors.append(f"#{i+1} unverified earlier interruption")
                continue
            group=openers[begin-1:last]
            prev=[gaps.get(p["step"]) for p in group]
            if None in prev or len({p["form"] for p in group})!=1 or any(abs(x-prev[0])>55 for x in prev):
                errors.append(f"#{i+1} earlier form or gap changed")
        history=openers[first-1:last]
        cm=[gaps.get(p["step"]) for p in history]
        if (None in cm or any(abs(c-cm[0])>55 for c in cm) or
                len({p["form"] for p in history})!=1):
            errors.append(f"#{i+1} different opener range or form")
        for later in rows[key:i]:
            plan=later.get("originPlan",0)
            if (later["attack"] and not later["player"] and later.get("asset")==copy.get("asset")
                    and later.get("segment")==1 and later["step"]<r["step"]
                    and 0<plan<later["id"] and rows[plan-1]["used"]=="echo_pair"):
                errors.append(f"#{i+1} superseded failure")
                break
    return errors


def verify(report, match=None):
    """Return per-recording counts. The caller decides whether to require the soft latency target."""
    rows = report["moves"]
    errors = []
    summary = collections.Counter()
    timings = []
    prior = 0
    events = set()
    starts = {True: [], False: []}
    engines = collections.Counter()
    linked, damage = collections.Counter(), collections.Counter()

    def check(ok, message):
        if not ok:
            errors.append(message)

    for number, row in enumerate(rows, 1):
        n = f"#{number}"
        step, who = row["step"], row["player"]
        check(number == row["id"] and step >= prior and step > 0, n + " order")
        prior = step
        key = (step, who, row["actorVersion"])
        check(key not in events, n + " duplicate action")
        events.add(key)
        check(0 < row["fromStep"] <= step and step - row["fromStep"] < 150, n + " evidence window")
        if row["attack"]:
            starts[who].append(step)
        answer = row.get("answer") or {}
        complete = bool(answer.get("complete")) and answer.get("reason") == "stop"
        summary["complete"] += complete
        check(complete, n + " incomplete " + (answer.get("error") or ""))
        options = row.get("options", [])
        choices = {entry.get("reply") or entry["label"]: entry for entry in options}
        check(2 <= len(choices) == len(options), n + " options")
        try:
            actual = json.loads(answer.get("text") or "")
        except ValueError:
            actual = None
        chosen = choices.get(actual) if isinstance(actual, str) else None
        valid = bool(chosen and complete and chosen == row.get("selection"))
        summary["valid"] += valid
        check(valid, n + " selected outside offer or mismatched")
        if valid:
            ms = answer["elapsedMs"]
            check(ms >= 0 and 0 <= answer["waitingMs"] <= ms and
                  answer["waitingMs"] + answer["roundTripMs"] == ms, n + " timing")
            check(answer["inputTokens"] > 0 and answer["outputTokens"] > 0, n + " token counts")
            if row.get("recovered"):
                summary["recovered"] += 1
                check(not row["appliedAt"] and not row["usedAt"], n + " archived action was applied")
            else:
                timings.append(ms)
                summary["inTime"] += ms <= 1500
                summary["over3s"] += ms >= 3000
            engines[answer.get("backend") or "ollama"] += 1
        accepted, used = row["appliedAt"], row["usedAt"]
        summary["adopted"] += bool(accepted)
        summary["executed"] += bool(used)
        if accepted:
            check(valid and step <= row["receivedAt"] <= accepted and accepted - step < 150
                  and answer.get("elapsedMs", 3000) < 3000 and row.get("polledMs", 0) < 3000,
                  n + " stale or invalid adoption")
        if used:
            check(accepted and used >= accepted and bool(row.get("used")), n + " unattributed execution")
        if row["contactAt"]:
            check(used and row["contactAt"] >= used, n + " unexecuted outcome")
        owner = row.get("parentPlan") or row.get("originPlan")
        if owner:
            check(not who and 0 < owner < number and 0 < rows[owner - 1]["usedAt"] <= step,
                  n + " invalid plan owner")
            if row["attack"]:
                linked[owner] += 1
                damage[owner] += row.get("damage", 0)
    for row in rows:
        i = row["id"]
        if "linkedAttacks" in row:
            check((row["linkedAttacks"], row["linkedDamage"]) == (linked[i], damage[i]),
                  f"#{i} incorrect plan total")
    for key in ("complete", "valid", "inTime", "adopted", "executed"):
        check(report[key] == summary[key], "counter " + key)
    check(report.get("recovered", 0) == summary["recovered"], "counter recovered")
    for player, key in [(True, "playerAttacks"), (False, "demonAttacks")]:
        check(report[key] == len(starts[player]), "counter " + key)
    if match is not None:
        if not match.get("droppedStrikes") and not match.get("droppedPlayerStarts"):
            from duel_impact_review import verify_impacts
            errors.extend(verify_pair_feedback(rows, match))
            errors.extend(verify_impacts(rows, match))
        mirror = match.get("mirror") or {}
        for player, key in [(True, "playerStarts"), (False, "demonStarts")]:
            check(mirror.get(key) == len(starts[player]), "unanswered combat starts " + key)
        if not match.get("droppedPlayerStarts"):
            check([s["step"] for s in match["playerStarts"]] == starts[True], "player attack steps")
        if not match.get("droppedOpponentBehaviors"):
            seen = [s for s in match["opponentBehaviors"] if s.get("branchState") != "selected"]
            executed = [s["step"] for s in seen if s.get("actionAsset") and
                        s.get("branchState") in ("", "started", None) and s.get("segment", 0) > 0]
            check(executed == starts[False], "demon attack steps")
            for row in rows:
                if row["usedAt"]:
                    check(any(e["step"] == row["usedAt"] and e.get("planId") == row["id"]
                              for e in seen), f"#{row['id']} missing execution trace")
                if row["attack"] and not row["player"] and "originPlan" in row:
                    check(any(e["step"] == row["step"] and e.get("actionAsset") == row["asset"]
                              and e.get("planId", 0) == row["originPlan"]
                              and e.get("parentPlanId", 0) == row["parentPlan"]
                              for e in seen), f"#{row['id']} different execution owner or clip")
        if not match.get("droppedStrikes") and "strikes" in match and all("damage" in r for r in rows):
            # Pair independent damage records with the last action on that
            # side, including multiple impacts from the same animation.
            observed = collections.Counter()
            for hit in match["strikes"]:
                left = hit["attacker"] == "Player"
                source = next((r for r in reversed(rows) if r["player"] == left
                               and r["attack"] and r["step"] <= hit["step"]), None)
                check(source and source["asset"] == hit["clip"], f"step {hit['step']} missing strike source")
                if source:
                    observed[source["id"]] += hit["lost"]
            for row in rows:
                check(row["damage"] == observed[row["id"]], f"#{row['id']} strike damage")
        if not match.get("droppedModelEvents"):
            requests = [e for e in match["llm"] if e["kind"] == "request"]
            triggers = [(e["requestId"], e["step"]) for e in requests]
            check(triggers == [(r["id"], r["step"]) for r in rows], "request identifiers")
            for event, row in zip(requests, rows):
                if "distanceCm" in row:
                    check(abs(event["distanceMetres"] * 100 - row["distanceCm"]) <= .501
                          and f"相距{row['distanceCm']}厘米" in row["observation"], f"#{row['id']} distance")
        if not match.get("droppedSequences") and rows and "sequence" in rows[0]:
            sources = {s["opener"]: s for s in match.get("sequences", [])}
            for attempt in match.get("sequenceReplies", []):
                owner = attempt["owner"]
                if owner == 0:
                    continue
                if not 0 < owner <= len(rows):
                    errors.append("missing sequence owner")
                    continue
                row = rows[owner - 1]
                source = sources.get(attempt["example"])
                check(row["sequence"] == attempt, f"#{owner} sequence disagreement")
                if not source:
                    errors.append(f"#{owner} missing sequence example")
                    continue
                check(0 < source["previous"] == attempt["previous"] < source["opener"] <= source["finish"]
                      < row["step"] <= attempt["begin"], f"#{owner} future sequence evidence")
                check(source["direction"] == attempt["direction"] and source["gait"] == attempt["gait"]
                      and source["stop"] - source["begin"] == attempt["travel"]
                      and source["opener"] - source["stop"] == attempt["pause"], f"#{owner} changed movement")
                if not attempt["opener"]:
                    check(not attempt["started"], f"#{owner} sequence before opening")
                    continue
                check(attempt["rest"] - attempt["begin"] == attempt["travel"] and
                      attempt["opener"] - attempt["rest"] == attempt["pause"] and
                      2 * attempt["actualMovement"] >= attempt["travel"], f"#{owner} incorrect execution rhythm")
                if source["end"] not in ("land", "dive"):
                    related = [r for r in rows if (r.get("parentPlan") or r.get("originPlan")) == owner
                               and r["attack"]]
                    observed = [(r["step"] - attempt["opener"], r["exampleStep"], r["asset"])
                                for r in related[:attempt["started"]]]
                    expected = [(step - source["opener"], step, asset) for step, asset in zip(
                        [source["opener"], *source["links"]], [source["clip"], *source["actions"]])]
                    check(observed == expected[:attempt["started"]] and
                          len(observed) == attempt["started"], f"#{owner} unverified continuation")
    if report.get("portrait"):
        p = report["portrait"]
        a = p.get("answer") or {}
        check(bool(a.get("complete") and a.get("reason") == "stop" and p.get("selected")
                   and p["selected"] in p["statements"] and a["text"] == '"' + p["selected"] + '"'),
              "incomplete or unsupported portrait")
        check(p["openers"] >= p["twoOrMore"] >= p["threeOrMore"] >= 0, "impossible chains")
        check(p["openers"] >= p["launches"] >= p["pursuits"] >= p["dives"] >= 0, "impossible air chains")
        if "liftChances" in p:
            check(p["launches"] >= p["liftChances"] >= p["pursuits"], "air opportunity count")
            check(p["groundChances"] == p["groundStops"] + p["groundFollows"] and
                  p["groundChances"] + p.get("groundInterrupted", 0) + p["launches"] <= p["openers"]
                  and min(p["groundStops"], p["groundFollows"]) >= 0, "ground opportunity count")
        if match is not None:
            check(p["openers"] == match["mirror"]["playerOpeners"], "opener evidence")
            if "firstStreak" in p and not match.get("droppedPlayerStarts"):
                # Derive the two bookends directly from the recorded attacks.
                # AirDiveLanding has no form and does not start another habit.
                forms = ["Fist", "Snap Kick", "Spin Kick", "Sweep Kick"]
                actions = [(x["step"], forms.index(x["form"])) for x in match["playerStarts"]
                           if x["segment"] == 1 and x["form"] in forms]
                check(len(actions) == p["openers"], "unaccounted ground openers")
                from duel_switch_review import verify_switches
                errors.extend(verify_switches(p,rows,actions))
                if "openingCentimetres" in p:
                    steps = {step for step, _ in actions}
                    gaps = [r["distanceCm"] for r in rows if
                            r["player"] and r["attack"] and r["step"] in steps]
                    cm = p.get("openingCentimetres") or []
                    check(len(gaps) == len(cm) == len(actions) and
                          all(abs(a-b) <= 1 for a,b in zip(cm,gaps)), "unsupported opener distances")
                    shift = 0
                    if len(cm) >= 7:
                        if all(x < 165 for x in cm[:3]):
                            shift = sum(x > 240 for x in cm[-4:])
                        elif all(x > 240 for x in cm[:3]):
                            shift = -sum(x < 165 for x in cm[-4:])
                    check(p["rangeChange"] == (shift if abs(shift) >= 3 else 0), "unsupported spacing change")
                if actions:
                    styles = [i for _,i in actions]
                    changes = [n for n in range(1,len(styles)) if styles[n] != styles[n-1]]
                    first = changes[0] if changes else len(styles)
                    last = changes[-1] if changes else 0
                    check(p["firstStyle"] == styles[0] and p["firstStreak"] == first and
                          p["lastStyle"] == styles[-1] and p["lastStreak"] == len(styles)-last and
                          p["switches"] == len(changes) and
                          p["lastChangeStep"] == (actions[last][0] if last else 0),
                          "unsupported chronology")
                else:
                    check(not p["firstStreak"] and not p["lastStreak"], "style without openers")
            if "liftChances" in p and not match.get("droppedLaunches"):
                attempts = match["launches"]
                check(len(attempts) == p["launches"] and
                      sum(e["followable"] for e in attempts) == p["liftChances"] and
                      sum(e["airStart"] > 0 for e in attempts) == p["pursuits"], "independent lift evidence")
            if p.get("strideExamples") and not match.get("droppedSequences"):
                names = {"Left": "左移", "Right": "右移", "In": "上步", "Out": "退步"}
                check(any(x["examples"] == p["strideExamples"] and x["length"] == p["strideLength"]
                          and ("strideStep" not in p or x["opener"] == p["strideStep"])
                          and names.get(x["direction"]) == p["strideDirection"]
                          and (x["opener"] - x["stop"]) * 20 == p["stridePauseMs"]
                          for x in match["sequences"]), "unsupported footwork")
    stats = dict(engine="|".join(sorted(engines)), player=len(starts[True]), demon=len(starts[False]),
                 other=len(rows) - sum(map(len, starts.values())), requests=len(rows),
                 **{k: summary[k] for k in ("complete", "valid", "inTime", "over3s", "recovered", "adopted", "executed")})
    for name, values in [("total", timings)] + [
            (k, [(r.get("answer") or {}).get(k, 0) for r in rows if not r.get("recovered")]) for k in
            ("waitingMs", "serverMs", "promptMs", "generateMs", "inputTokens", "outputTokens")]:
        for label, p in [("Median", .5), ("P95", .95), ("Max", 1.0)]:
            stats[name + label] = percentile(values, p)
    stats["errors"] = len(errors)
    return stats, errors


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path, nargs="+", help="Single report JSON or QA match directory")
    parser.add_argument("--csv", type=Path)
    parser.add_argument("--require-target", action="store_true")
    args = parser.parse_args()
    summaries = []
    failed = False
    for source in args.source:
        match = None
        if source.is_dir():
            path = source / "match" if (source / "match").is_dir() else source
            reports = list((path / "MoveReports").glob("*.json"))
            if len(reports) != 1:
                parser.error(f"{path}: expected one report, got {len(reports)}")
            match = read_json(path / "round.json")
            report = reports[0]
            name = path.parent.name if path.name == "match" else path.name
        else:
            report = source
            name = source.stem
        stats, errors = verify(read_json(report), match)
        failed |= bool(errors or args.require_target and stats["inTime"] != stats["requests"])
        summaries.append(dict(name=name, **stats))
        print(name, f"{stats['valid']}/{stats['requests']} valid, {stats['inTime']} in target,",
              f"median/p95/max {stats['totalMedian']}/{stats['totalP95']}/{stats['totalMax']} ms,",
              f"{stats['adopted']} applied, {stats['executed']} executed, {stats['errors']} problems")
        if errors:
            print(", ".join(errors[:12]), file=sys.stderr)
    if args.csv:
        with args.csv.open("w", encoding="utf-8-sig", newline="") as stream:
            writer = csv.DictWriter(stream, fieldnames=summaries[0].keys())
            writer.writeheader()
            writer.writerows(summaries)
    return int(failed)


if __name__ == "__main__":
    raise SystemExit(main())
