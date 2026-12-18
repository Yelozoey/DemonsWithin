"""Cross-check AH round exports and step-level actions without running Unity."""
import argparse
import csv
import json
from pathlib import Path

from duel_mirror_review import review as review_mirror


def require(test, message):
    if not test:
        raise ValueError(message)


def read_csv(path):
    with path.open(encoding="utf-8-sig", newline="") as src:
        return list(csv.DictReader(src))


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def check_moves(name, moves, score, data):
    player = {}
    demon = []
    copied = []
    for item in moves:
        if int(item["segment"]) != 1:
            continue
        step = int(item["step"])
        if item["actor"] == "player":
            player[step] = item["style"]
        else:
            demon.append(step)
            if item["source"] == "Imitation":
                origin = int(item["example"])
                require(origin < step and player.get(origin) == item["style"], f"{name} unsupported copy at {step}")
                copied.append((step, origin))
    require(len(player) == int(score["openers"]) == data["mirror"]["playerOpeners"], name+" player count")
    require(len(demon) == int(score["replies"]) == data["mirror"]["demonOpeners"], name+" demon count")
    require(len(copied) == int(score["copied"]), name+" copy count")
    require(0 < min(player) < min(demon) and len(demon) <= len(player), name+" opening order")
    if score["arm"] == "ag":
        return
    events = data["personalityEvents"]
    annotated = [(e["step"], e["evidenceStep"]) for e in events if e["kind"] == "copy"]
    require(copied == annotated, name+" audit mismatch")
    for e in events:
        kind, step, ref = e["kind"], e["step"], e["evidenceStep"]
        if kind == "preference":
            require(step in player, name+" invented sample")
        elif kind in ("reserve_dodge", "leave_chain", "copy"):
            require(ref in player and ref < step and e["samples"] >= 2, name+" stale evidence")
        elif kind in ("echo", "correct", "return_interrupted"):
            require(any(r["kind"] == "after_hit" and r["step"] == ref < step for r in events), name+" no recovery")
    if score["script"] == "mixed":
        require(not copied and data["personality"]["matches"] == 0, name+" mixed wrongly copied")
    if score["script"] == "switch":
        prefs = [e["value"] for e in events if e["kind"] == "preference"]
        require(prefs[:5] == ["unknown","snap","snap","unknown","sweep"], name+" switch delay")
        require(any(player[s] == "sweep" for _, s in copied), name+" switch never played")


def check_pairs(rows):
    fields = ("period", "offset", "stop", "style")
    keys = {(str(v),str(o),str(s),"0") for v in (6,10,12,13) for o in (2,5) for s in (0,3)}
    for policy in ("1", "-1"):
        subset = [r for r in rows if r["policy"] == policy]
        require(len(subset) == len(keys) and {tuple(r[k] for k in fields) for r in subset} == keys,
                "missing timing pair")
        for stop in ("0","3"):
            group = [r for r in subset if r["stop"] == stop]
            print("held out", policy, stop, {k:sum(int(r[k]) for r in group)
                                            for k in ("taken", "dealt", "replies")},
                  "demon HP zero", sum(int(r["taken"]) == 300 for r in group))


def review(root):
    starts = read_csv(root / "starts.csv")
    scores = read_csv(root / "scores.csv")
    keyed = {(r["arm"], r["script"]): r for r in scores}
    scripts = "fist snap spin sweep switch patient chain mixed stop chainSlow chainSnap chainSpin chainSweep".split()
    require(len(keyed) == len(scores) == len(scripts)*2, "missing pairs")
    for arm in ("ag","ah"):
        for script in scripts:
            name = arm+"-"+script
            check_moves(name, [r for r in starts if r["arm"] == arm and r["script"] == script],
                        keyed[arm, script], read_json(root / (name+".json")))
        for group, names in [("four styles",scripts[:4]), ("all",scripts)]:
            print(arm, group, {field:sum(int(keyed[arm,s][field]) for s in names)
                               for field in ("copied","replies","damageTaken","damageDealt")})
    checks = read_csv(root/"controlled.csv")
    require(len(checks) >= 32 and all(c["expected"] == c["actual"] for c in checks), "controlled cases")
    fixture = read_json(root / "post-hit.json")
    observed = [e for e in fixture["personalityEvents"] if e["kind"] == "after_hit" and e["value"] == "Guard"]
    require(len(observed) >= 2, "missing post-hit examples")
    for e in observed:
        require(any(s["attacker"] == "Demon" and s["result"] == "Hit" and s["step"] == e["evidenceStep"]
                    for s in fixture["strikes"]), "missing hit")
    require(any(e["kind"] == "echo" and e["value"] == "Guard" and e["step"] > observed[1]["step"]
                for e in fixture["personalityEvents"]), "missing guard response")
    check_pairs(read_csv(root / "held-out.csv"))
    print("controlled checks", len(checks))
    review_mirror(root / "local")
    review_mirror(root / "live")
    session = read_json(root / "live/live-resume.json")
    profiles = []
    closed = set()
    for event in session["llm"]:
        if event["kind"] == "branch_intent_closed":
            closed.add(event["requestId"])
        if event["kind"] == "branch_setup_started":
            require(event["requestId"] not in closed, "started a closed route")
        if event["kind"] == "request":
            sent = json.loads(event["modelContext"])["personality"]
            saved = json.loads(event["contextJson"])["personality"]
            require(sent == saved, "incorrect profile sent to model")
            profiles.append((event["step"], sent["phase"], sent["style"], sent["matches"]))
    require(any(p[1] == "mirror" and p[3] >= 2 for p in profiles), "missing learned profile")
    print("live profiles", profiles)
    print("live openers", [(b["step"], b["source"], b["planId"], b["style"]) for b in
                          session["opponentBehaviors"] if b["segment"] == 1 and b.get("clip")])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    review(parser.parse_args().folder)
