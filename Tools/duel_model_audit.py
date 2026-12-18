"""Audit Windows -duelModelCheck exports. Run with Python 3.10+ and the test directory."""
import argparse
import json
import math
import statistics
import struct
from collections import Counter
from pathlib import Path


def require(condition, error):
    if not condition:
        raise ValueError(error)


def film_markers(path):
    data = path.read_bytes()
    require(len(data)>=47 and data[:4] in (b"DWM3", b"DWM4"), "Expected DWM3 or DWM4")
    identity = data[:4] == b"DWM4"
    metadata = 139 if identity else 125
    stride, count = struct.unpack_from("<ii", data, 39)
    require(stride > 0 and count > 0 and len(data) == 47 + count * (metadata + stride), "Bad film length")
    labels = {7: "mirror_live", 8: "mirror_history", 9: "punish_recovery", 10: "bait_step",
              11: "local_followup"}
    examples = {}
    markers = []
    last = None
    last_step = 0
    for i in range(count):
        start = 47 + i * (metadata + stride)
        tag = data[start + 111]
        example, source, number = struct.unpack_from("<iii", data, start + 112)
        left = right = move = 0
        if identity:
            step, left, right, form, move = struct.unpack_from("<iHHBB", data, start+125)
            origin, = struct.unpack_from("<i", data, start+135)
            if origin:
                require(0 < origin < source < step and tag == 11 and
                        origin in examples and examples[origin][1] == 2, "Invalid sequence source")
            require(step>=last_step and form<=4 and move<=8, "Bad action metadata")
            last_step = step
        key = tag, source
        if tag in labels and key != last:
            seconds = struct.unpack_from("<f", data, start)[0]
            if tag == 7:
                require(source > 0 and number >= (1 if identity else 2), "Missing current example")
            if tag == 8:
                require(source == 0 and number > 0, "Invalid previous example")
            if tag == 11:
                require(source > 0 and source in examples and
                        (number >= 2 or identity and examples[source][1] == 4), "Missing earlier followup")
            if identity and tag in (7,11):
                require(source in examples and right and examples[source][0] == right and source < step,
                        "Wrong source action in comparison")
            markers.append([round(seconds, 2), labels[tag]])
        if example:
            examples.setdefault(example,(left,move))
        last = key
    return markers


def evaluate_actions(actions, events, starts):
    # The same request can lead to several openers. Never join on request ID alone.
    keys = [(rid, at, name) for rid, at, name, _, _ in actions
            if name in ("bait_step", "punish_recovery")]
    results = dict.fromkeys(keys, "pending")
    require(len(results) == len(keys), "Duplicate action")
    attacks = {int(s[0]) for s in starts if s[1] == "player"}
    strikes = {"Hit", "Miss", "Guarded", "Parried", "Mikiri", "Dodged"}
    for e in events:
        bait = e["kind"] == "bait_outcome"
        if not bait and (e["kind"] != "outcome" or e["tactic"] != "punish_recovery"):
            continue
        evidence = e.get("evidence")
        if not evidence and not bait:  # Older logs lack a unique start step.
            continue
        require(len(evidence) == (2 if bait else 1), "Malformed outcome")
        at, reason = evidence[0], e["reason"]
        key = (e["requestId"], at, e["tactic"])
        require(key in results and results[key] == "pending" and at <= e["step"], "Unmatched outcome")
        if bait:
            reply = evidence[1]
            require(e["tactic"] == "bait_step" and reason in strikes | {"no_response", "interrupted", "superseded"},
                    "Invalid bait result")
            if reply:
                require(at < reply <= e["step"] and reply in attacks and reason != "no_response",
                        "Invalid response")
            else:
                require(reason in ("no_response", "superseded"), "No player opener")
        results[key] = reason
    counters = Counter(v for k, v in results.items() if k[2] == "punish_recovery")
    baits = Counter(v for k, v in results.items() if k[2] == "bait_step")
    resolved = sum(counters[s] for s in strikes)
    return dict(counter=dict(counters), resolved=resolved, hits=counters["Hit"],
                hitRate=counters["Hit"] / resolved if resolved else None,
                bait=dict(baits), whiffs=baits["Miss"])


def verify_bait_feedback(events):
    # Window end can precede actual dispatch. Compare against information known when sealed.
    history, rests, reports = [], [], []
    for e in events:
        if e["kind"] == "bait_outcome" and e["reason"] not in ("superseded", "interrupted"):
            value = "MissWithDefense" if e["reason"] == "Miss" and e.get("basis") == "with_defense" else e["reason"]
            history.append((e["step"], value))
        elif e["kind"] == "bait_rest":
            require(history and history[-1][0] == e["step"], "Rest without outcome")
            rests.append((e["step"], e["observedSeconds"] + 4.5))
        elif e["kind"] == "style_executed" and e["tactic"] == "bait_step" and rests:
            require(e["observedSeconds"] >= rests[-1][1] - .001, "Bait executed during cooldown")
        elif e["kind"] == "request":
            payload = json.loads(e["modelContext"])
            style = payload.get("playerStyle", {})
            if "baitRestMs" not in style:
                continue
            window = json.loads(e["contextJson"])
            end = window["toStep"]
            previous = next((v for s, v in reversed(history) if s <= end), "")
            require((style.get("baitLast") or "") == previous, "Stale or future bait result")
            deadline = next((t for s, t in reversed(rests) if s <= end), 0)
            remaining = max(0, deadline - window["toSeconds"]) * 1000
            require(abs(style["baitRestMs"] - remaining) < 4, "Incorrect cooldown")
            choices = next((g["branches"] for g in payload["goals"] if g["goal"] == "read_style"), [])
            if style["baitRestMs"]:
                require("bait_step" not in choices, "Bait offered during cooldown")
            if previous:
                reports.append(dict(step=end, last=previous, restMs=style["baitRestMs"], choices=choices))
    return dict(rests=len(rests), reports=reports)


def audit_run(run):
    requests, selected, active, profile_actions = {}, {}, {}, []
    reasons, latencies = Counter(), []
    starts = [x.split(",") for x in run["starts"] if ",demon," in x]
    actual = {(int(s[0]), int(s[4]), s[5]) for s in starts if s[3] == "LlmPlan"}
    early = []
    for e in run["events"]:
        kind, rid = e["kind"], e["requestId"]
        if kind == "style_replan":
            early.append([e["step"], e["reason"]])
        if kind == "request":
            require(rid not in requests and run["mode"] == "LLM", "Unexpected model request")
            requests[rid] = json.loads(e["modelContext"])
        elif kind == "selected":
            offers = {item["goal"]: item["branches"] for item in requests[rid]["goals"]}
            names = e["branches"]
            require(2 <= len(set(names)) == len(names) <= 4 and
                    set(names).issubset(offers[e["goal"]]), "Invalid selection")
            selected[rid] = e
            latencies.append(e["latencyMs"])
        elif kind == "strategy_applied":
            require(selected[rid]["branches"] == e["branches"] and
                    selected[rid]["goal"] == e["goal"], "Unselected strategy")
            active[rid] = e
        elif kind == "rejected":
            reasons[e["reason"]] += 1
        elif kind == "style_executed":
            tactic = e["tactic"]
            require(active[rid]["goal"] == "read_style" and tactic in active[rid]["branches"]
                    and e["step"] >= active[rid]["step"], "Unapproved execution")
            profile = requests[rid]["playerStyle"]
            prior, step = e["evidence"]
            if prior:
                require(profile["priorAvailable"] and profile["priorRound"] == prior and step == 0,
                        "History unavailable")
            else:
                require(0 < step < e["step"] and profile["matches"] * 2 > profile["recent"],
                        "Missing opener evidence")
            if tactic != "bait_step":
                require((e["step"], rid, tactic) in actual and e["clip"], "Missing real strike")
            profile_actions.append([rid, e["step"], tactic, prior, step])
    if run["mode"] == "LLM":
        require(requests and any("playerStyle" in r for r in requests.values()), "No style context")
    else:
        require(not requests and not actual, "Control leaked model execution")
    return dict(ticks=run["ticks"], hp=[run["hp"], run["enemyHp"]], attacks=len(starts),
                modelStarts=len(actual), requests=len(requests), selected=len(selected),
                active=len(active), rejected=dict(reasons), latencies=latencies, early=early,
                actions=profile_actions, feedback=verify_bait_feedback(run["events"]),
                effects=evaluate_actions(profile_actions, run["events"], [s.split(",") for s in run["starts"]]))


def bait_trials(run):
    starts = {int(s.split(",")[0]): s.split(",")[2] for s in run["starts"] if ",player," in s}
    trials = {}
    for e in run["events"]:
        if e["kind"] == "style_executed" and e["tactic"] == "bait_step":
            trials[e["requestId"], e["step"]] = dict(plan=e["requestId"], start=e["step"],
                startMetres=round(e["distanceMetres"], 3), result="pending")
        if e["kind"] == "bait_outcome":
            start, reply = e["evidence"]
            record = trials[e["requestId"], start]
            require(record["result"] == "pending", "Duplicate bait result")
            if reply:
                require(reply in starts and start < reply <= e["step"], "Invalid reply step")
            record.update(result=e["reason"], defense=e.get("basis") or "unknown",
                          reply=starts.get(reply), leadSteps=reply-start if reply else None,
                          endMetres=round(e["distanceMetres"], 3))
    return list(trials.values())


def audit_chain(folder):
    run = json.loads((folder / "chain-LLM.json").read_text(encoding="utf-8-sig"))
    record = audit_run(run)
    links, copies, profiles = {}, [], []
    for line in run["links"]:
        at, actor, move, example = line.split(",")
        if actor == "player" and int(example):
            require(at == example, "Wrong demonstration step")
            links[int(at)] = move
        elif actor == "demon" and int(example):
            require(int(at) > int(example) and links.get(int(example)) == move, "Wrong link copied")
            copies.append([int(example), int(at), move])
    for event in run["events"]:
        if event["kind"] != "request":
            continue
        style = json.loads(event["modelContext"]).get("playerStyle", {})
        votes = style.get("followupVotes", 0)
        if not votes:
            continue
        require(style["followup"] == "Quick" and 2 <= votes <= min(6, sum(t <= event["step"] for t in links)),
                "Invalid model followup evidence")
        profiles.append([event["step"], style["openerCm"], votes])
    require(any(cm > 0 for _, cm, _ in profiles), "Missing distance with followup")
    film = folder / "chain-LLM.dwm"
    markers = film_markers(film)
    require(bool(copies) == any(label == "local_followup" for _, label in markers), "Copy marker mismatch")
    return dict(record, profiles=profiles, copies=copies, film=markers, baitTrials=bait_trials(run))


def audit_reactions(folder):
    run = json.loads((folder / "react-LLM.json").read_text(encoding="utf-8-sig"))
    require(run["script"] == "react" and run["mode"] == "LLM", "Wrong reaction test")
    record = audit_run(run)
    trials = bait_trials(run)
    for trial in trials:
        lead = trial.get("leadSteps")
        trial["reactionPress"] = next((s for s in run["reactions"] if lead and
                                      trial["start"] <= s < trial["start"] + lead <= s + 9), None)
    return dict(record, reactionPresses=run["reactions"], baitTrials=trials,
                film=film_markers(folder / "react-LLM.dwm"))


def audit(folder):
    results = {}
    for script in ("switch", "pressure", "timing"):
        for mode in ("Fixed", "Adaptive", "LLM"):
            name = f"{script}-{mode}"
            run = json.loads((folder / (name + ".json")).read_text(encoding="utf-8-sig"))
            require((run["script"], run["mode"]) == (script, mode), "Mismatched run")
            record = results[name] = audit_run(run)
            if mode == "LLM":
                record["baitTrials"] = bait_trials(run)
                markers = film_markers(folder / (name + ".dwm"))
                executed = {("mirror_history" if prior else "mirror_live") if action == "mirror_opener"
                            else action for _, _, action, prior, _ in record["actions"]}
                if any(label == "local_followup" for _, label in markers):
                    require(any(",demon," in s and not s.endswith(",0") for s in run["links"]),
                            "Missing local continuation")
                    executed.add("local_followup")
                require(all(label in executed for _, label in markers), "Film shows an unexecuted tactic")
                record["film"] = markers
    times = sorted(t for r in results.values() for t in r["latencies"])
    require(times, "No real selections")
    summary = {k: sum(r[k] for r in results.values())
               for k in ("requests", "selected", "active", "modelStarts")}
    summary["medianSelectedMs"] = statistics.median(times)
    summary["p90SelectedMs"] = times[math.ceil(.9 * len(times)) - 1]
    summary["actions"] = dict(Counter(a[2] for r in results.values() for a in r["actions"]))
    for field in ("counter", "bait"):
        summary[field] = dict(sum((Counter(r["effects"][field]) for r in results.values()), Counter()))
    summary["unassistedMisses"] = sum(t["result"] == "Miss" and t["defense"] == "no_defense"
                                       for r in results.values() for t in r.get("baitTrials", []))
    return {"summary": summary, "runs": results}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--chain", action="store_true", help="Audit a -chainCheck run")
    mode.add_argument("--react", action="store_true", help="Audit a -reactCheck run")
    args = parser.parse_args()
    analyze = audit_chain if args.chain else audit_reactions if args.react else audit
    print(json.dumps(analyze(args.directory), indent=2, ensure_ascii=False))

