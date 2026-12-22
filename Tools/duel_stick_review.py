"""Audit a live movement or foot release experiment (82, 84–86, 88). Keep runs separate."""
import argparse
import csv
import itertools
from collections import Counter, defaultdict
from pathlib import Path

from duel_move_review import percentile, read_json, verify

ROUTES = ("chase_far", "cut_angle", "circle_safe", "draw_step")
BLINK = "blink_intercept"
R10 = "215903520198e9187673e913037f0f16893181a7941a928fd3a3ff9eaddfe9bf"


def check_paths(rows):
    """Check physical receipts independently of the report's aggregate counters."""
    by_id = {row["id"]: row for row in rows}
    reasons, attacks, rechecks = [], set(), set()
    for row in rows:
        num = row["id"]
        direction = (row.get("selection") or {}).get("tactic")
        trace = row.get("travel") or {}
        first = row.get("usedAt", 0)
        parent = row.get("spacingOf", 0)

        def expect(condition, message):
            if not condition:
                reasons.append(f"#{num} {message}")

        if parent:
            expect(row["player"] and not row["attack"] and parent in attacks and
                   parent < row["step"] and parent not in rechecks and row["observedMs"] >= 120,
                   "duplicate or ungrounded spacing read")
            rechecks.add(parent)
        if row["player"] and row["attack"]:
            attacks.add(row["step"])
        if row.get("coverStart"):
            loss = by_id.get(row["coverLoss"], {})
            source = by_id.get(row["coverPlan"], {})
            expect(loss.get("firstResult") == "Hit" and loss["firstImpact"] < row["step"]
                   and source.get("used") == "cover_string" and 0 < source["usedAt"] <= row["firstImpact"]
                   and row["firstResult"] == "Guarded" and row["firstImpact"] < row["coverStart"]
                   <= row["coverLast"] <= row["firstImpact"] + 33, "invalid continued block")
        if row.get("followedTravel"):
            prior = by_id.get(row["followedTravel"], {}).get("travel") or {}
            expect(prior.get("followedBy") == num, "missing previous movement")
        if first and direction == BLINK:
            expect(any(r.get("originPlan") == num and r.get("asset") == "BlinkStrike" and r["attack"]
                       and not r["player"] and r["step"] == first for r in rows),
                   "no blink at claimed takeoff")
        if first and direction in ROUTES:
            expect(trace.get("planId") == num, "missing displacement receipt")
        if not trace.get("planId"):
            continue
        expect(trace["planId"] == num and direction in ROUTES and direction == trace["tactic"] and
               row["appliedAt"] > 0 and first == trace["firstStep"], "wrong movement owner")
        expect(trace["inputSteps"] >= trace["movedSteps"] >= 0 and trace["pauses"] >= trace["resumes"]
               and 0 <= trace["minPower"] <= trace["maxPower"] <= 1.0001,
               "invalid command or pause counters")
        expect(abs(trace["moved"] - .02 * trace["movedSteps"]) < .001
               and abs(trace["commanded"] - .02 * trace["inputSteps"]) < .001
               and trace["setupSeconds"] + trace["moved"] <= trace["commanded"] + .001,
               "movement clock includes a hold")
        expect(row.get("linkedDamage", 0) == 0, "follow-up damage counted as movement")
        if first:
            expect(row["appliedAt"] <= first <= trace["lastStep"] <= trace["endedAt"]
                   and trace["lastStep"] - row["step"] <= 150 and trace["movedSteps"] > 0 and trace["path"] > 0,
                   "outside physical window or no displacement")
        else:
            expect(trace["movedSteps"] == 0 and trace["path"] == 0, "unattributed movement")
        if trace["continuedFrom"]:
            prev = by_id.get(trace["continuedFrom"], {}).get("travel") or {}
            expect(0 < trace["continuedFrom"] < num and prev.get("tactic") == direction and
                   prev["endedAt"] == row["appliedAt"] and prev["lastStep"] + 1 >= prev["endedAt"],
                   "unrelated previous order")
        if trace["followedBy"]:
            shot = by_id.get(trace["followedBy"], {})
            expect(shot.get("followedTravel") == num and shot["attack"] and not shot["player"] and
                   trace["lastStep"] <= shot["step"] == trace["afterAttack"] <= trace["lastStep"] + 16 and
                   (shot.get("strike") or "") == (trace.get("followResult") or "") and
                   shot.get("damage", 0) == trace["followDamage"], "wrong following strike")
    return reasons


def check_releases(wagers, steps, moves):
    """Link a release-based prediction to two past attacks and actual 50 Hz poses."""
    frames = {int(r["step"]): r for r in steps}
    attacks = {r["step"]: r for r in moves if r["player"] and r["attack"]}
    plans = {r.get("id"): r for r in moves}
    issues, seen = [], set()
    for w in wagers:
        if w["trigger"] != "Guard":
            continue
        a, b, cue, due, bet, used, real, hit = (int(w[k]) for k in
            ("second", "third", "pose", "expected", "committed", "applied", "actual", "contact"))
        old = [attacks.get(i, {}) for i in (a, b)]
        if not (0 < a < b < cue and old[0].get("asset") == old[1].get("asset") and
                all(r.get("asset") and i <= r.get("firstImpact", 0) < cue and
                    r.get("strike") not in ("Miss", "Interrupted", "None") for i, r in zip((a, b), old))):
            issues.append(f"#{bet} two past contacts required")
        if not (cue not in seen and frames.get(cue - 1, {}).get("target") == "Ready" and
                all(frames.get(i, {}).get("target") == "Guard" for i in range(cue - 13, cue - 1)) and
                cue + 6 <= bet < due and (not real or bet < real)):
            issues.append(f"#{bet} premature, late or repeated prediction")
        owner = int(w["plan"])
        if owner and used:
            plan = plans.get(owner, {})
            if not (w["choice"] == "step" and (plan.get("selection") or {}).get("tactic") == "step_on_beat"
                    and 0 < plan["step"] <= plan["appliedAt"] <= bet and plan["usedAt"] == used):
                issues.append(f"#{bet} missing or mismatched side-step order")
            if "scheduled" in w:
                # Rebuild the fixed-time decision from the earlier contacts.
                # Neither the present strike nor its result may affect it.
                delays = [r.get("firstImpact", 0) - i for i, r in zip((a, b), old)]
                scheduled = max(bet, due + min(16, sum(delays) // 2) - 7)
                if int(w["scheduled"]) != scheduled or not scheduled <= used <= scheduled + 3:
                    issues.append(f"#{bet} schedule inconsistent with past contacts")
        seen.add(cue)
        if used and (used < bet or frames.get(used, {}).get("phase") !=
                     ("Guard" if w["choice"] == "guard" else "Dodge")):
            issues.append(f"#{bet} missing physical defense")
        if w["outcome"] == "covered":
            shot = attacks.get(real, {})
            if not (used and used <= hit and shot.get("firstImpact") == hit and
                    shot.get("strike") == w["result"] and w["result"] in ("Guarded", "Dodged")):
                issues.append(f"#{bet} unconfirmed defense result")
    return issues


def animation(steps):
    """Group uninterrupted Ready locomotion. Turns and gait changes stay in one group."""
    counts = Counter()
    for moving, series in itertools.groupby(steps, lambda s: s["phase"] == "Ready" and s["wants"] == "True"):
        if not moving:
            continue
        group = list(series)
        phases = [key for key, _ in itertools.groupby(s["phaseAnim"] for s in group)]
        counts["spans"] += 1
        counts["steps"] += len(group)
        counts["short"] += len(group) < 7
        counts["root"] += sum(s["stride"] == "True" for s in group)
        counts["restarts"] += phases.count("Start") > 1 or "Start" in phases[1:] and phases[0] == "Loop"
        counts["drops"] += any(s["phaseAnim"] in ("Idle", "Stop") for s in group[1:])
    return counts


def load_csv(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))


def release_path(series):
    """Use a consistent 20 ms reference. A low ankle is only a proxy for contact."""
    hz = int(series[0]["hz"])
    ground, high = [], 0
    stride = sum(float(s["rootTravel"]) for s in series if float(s["time"]) >= 0)
    for before, after in zip(series, series[1:]):
        if not 0 <= float(after["time"]) <= .32:
            continue
        high += min(float(after[k+"Y"]) for k in ("left", "right")) > .103
        for k in ("left", "right"):
            if max(float(row[k+"Y"]) for row in (before, after)) <= .079:
                ground.append(float(after[k+"Slide"]) * hz / 50)
    return stride, max(ground, default=0.), high / hz


def release_inputs(inputs, steps):
    reasons, frames = [], defaultdict(list)
    for row in steps:
        frames[int(row["id"])].append(row)
    if set(frames) != set(range(len(inputs))):
        reasons.append("missing or unexpected release input trace")
    for i, action in enumerate(inputs):
        group = frames[i]
        if not group or action["accepted"] != "True" or action["initial"] != "Stop":
            reasons.append(f"input {i} did not interrupt a stop on its first step")
            continue
        if (len(group) != 1 + int(action["hz"]) // 8 or
                any(int(r["step"]) != j or r["order"] != action["action"] or
                    any(r[k] != action[k] for k in ("hz", "sign", "gait", "delay"))
                    for j, r in enumerate(group))):
            reasons.append(f"input {i} step mismatch")
        if action["action"] == "guard" and any(float(r["root"]) > .001 for r in group):
            reasons.append(f"input {i} stationary guard displaced")
        for a, b in zip(group, group[1:]):
            if float(b["root"]) > .60 and (a["hidden"] != "True" or action["action"] != "quick"):
                reasons.append(f"input {i} unexplained jump")
    return reasons


def review_release(folder):
    steps = load_csv(folder / "release.csv")
    inputs = load_csv(folder / "release-input.csv")
    issues = release_inputs(inputs, load_csv(folder / "release-steps.csv"))
    groups = [list(s) for _, s in itertools.groupby(steps, key=lambda r: int(r["id"]))]
    if len(groups) != 96 or any(int(g[0]["id"]) != i for i, g in enumerate(groups)):
        issues.append("expected all 96 release points")
    if Counter(i["action"] for i in inputs) != {k: 48 for k in ("reverse", "quick", "guard", "dodge")}:
        issues.append("expected 48 interruptions per action")
    travel, drift, air = [], [], []
    for i, g in enumerate(groups):
        hz = int(g[0]["hz"])
        if (hz not in (30, 50, 60) or len(g) != 4 + hz * 2 or
                any(abs(float(r["time"]) - (j-4)/hz) > .00001 for j, r in enumerate(g)) or
                [p for p, _ in itertools.groupby(r["phase"] for r in g[4:])] != ["Stop", "Idle"]):
            issues.append(f"stop {i} lost frames or restarted")
        distance, low, high = release_path(g)
        travel.append(distance)
        drift.append(low)
        air.append(high)
        if distance > .75 or low > .10 or high > .2:
            issues.append(f"stop {i} excessive travel, low ankle speed or time with both feet up")
    if travel:
        print(folder.name, "releases", len(travel), "interruptions", len(inputs))
        print("mean stop m", round(sum(travel)/len(travel), 3),
              "mean peak low ankle cm per 20 ms", round(sum(drift)*100/len(drift), 2),
              "mean both ankles high ms", round(sum(air)*1000/len(air)))
    print("issues", len(issues), *issues[:12])
    return issues


def review(folder):
    if (folder / "release.csv").is_file():
        return review_release(folder)
    scripts = load_csv(folder / "live.csv")
    all_steps = load_csv(folder / "live-steps.csv")
    problems, decision_time, moves = [], [], []
    frames = defaultdict(list)
    totals = Counter()
    for row in all_steps:
        frames[row["script"]].append(row)
    names = [s["script"] for s in scripts]
    wagers = defaultdict(list)
    if (folder / "live-cues.csv").is_file():
        for event in load_csv(folder / "live-cues.csv"):
            wagers[event["script"]].append(event)
        if set(wagers) - set(names):
            problems.append("prediction with unknown script")
    elif any(name.startswith("hold") for name in names):
        problems.append("missing live-cues.csv")
    if not names or len(names) != len(set(names)) or set(names) != set(frames):
        problems.append("missing or repeated script")
    for info in scripts:
        name = info["script"]
        candidates = list((folder / name).glob("*.json"))
        if len(candidates) != 1:
            problems.append(name + ": expected a single report")
            continue
        report = read_json(candidates[0])
        rows = report["moves"]
        stats, issues = verify(report)
        issues.extend(check_releases(wagers[name], frames[name], rows))
        problems.extend(name + " " + why for why in issues + check_paths(rows))
        if stats["requests"] != int(info["answers"]) or stats["inTime"] != len(rows):
            problems.append(name + ": late or missing answer")
        if [int(s["step"]) for s in frames[name]] != list(range(1, int(info["steps"]) + 1)):
            problems.append(name + ": lost simulation steps")
        if any(r["answer"].get("weights") != R10 or not r["answer"]["backend"].startswith("llama.cpp/") for r in rows):
            problems.append(name + ": unexpected model backend or weights")
        if name == "quiet" and stats["demon"]:
            problems.append(name + ": unprovoked attack")
        if frames[name] and frames[name][0].get("presenting") == "True":
            totals.update(animation(frames[name]))
        moves.extend(rows)
        decision_time.extend(r["answer"]["elapsedMs"] for r in rows)
    print(folder.name, "scripts", len(scripts), "answers", len(decision_time),
          "median/p95/max ms", *(percentile(decision_time, p) for p in (.5, .95, 1.0)),
          "rechecks", sum(bool(r.get("spacingOf")) for r in moves))
    for key in ROUTES + (BLINK,):
        picked = [r for r in moves if (r.get("selection") or {}).get("tactic") == key]
        print(key, "offered/picked/applied/used", sum(any(o["tactic"] == key for o in r["options"]) for r in moves),
              len(picked), sum(bool(r["appliedAt"]) for r in picked), sum(bool(r["usedAt"]) for r in picked))
    if any(wagers.values()):
        print("predictions", dict(Counter((w["trigger"], w["outcome"]) for ws in wagers.values() for w in ws)))
    if totals:
        print("animation", dict(totals))
        if totals["restarts"] or totals["drops"]:
            problems.append("repeated start or stop inside a continuous stride")
    print("issues", len(problems), *problems[:12], sep=" ")
    return problems


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    raise SystemExit(int(bool(review(parser.parse_args().folder))))
