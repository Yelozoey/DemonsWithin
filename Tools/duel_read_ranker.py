"""Paired Unity tests of thrust-counter history, conditional on a common probing phase."""
import argparse
import json
import math
from collections import Counter, defaultdict
from pathlib import Path

from duel_opener_ranker import (ALTERNATIVES, FEATURES as LEGACY_FEATURES, NEW, OPTIONS, PREFIX,
                                PROFILES, read, require, ridge, score, vector, write)
from duel_value import interval


FEATURES = "bias distance hp retreat guard kick2 kick3 thrust delayed seen reads rate lastRead recency age".split()
STABLE = ("ignore", "read")
CHANGES = ("learn", "abandon")
ARMS = ("original", *OPTIONS)
RESULTS = {"Miss", "Hit", "Guarded", "Parried", "Dodged", "Mikiri"}


def features(state):
    step, forecast, h = state["step"], state["forecast"], state["history"]
    starts, ends, results = h["starts"], h["ends"], h["results"]
    n = len(ends)
    require(0 < n == len(starts) == len(results) and all(
        prior < start <= end < step and verdict in RESULTS
        for prior, start, end, verdict in zip([0] + ends[:-1], starts, ends, results)
    ), "Overlapping, future or incomplete thrust evidence")
    reads = [t for t, v in zip(ends, results) if v == "Mikiri"]
    before = state["before"]
    p, d = before["player"], before["demon"]
    dx, dz = (p["position"][k] - d["position"][k] for k in ("x", "z"))
    require(all(math.isfinite(x) for x in (dx, dz, d["health"], p["health"])), "Invalid state")
    move = state["original"]
    return [1, (dx*dx + dz*dz)**.5 - 1.5, (d["health"] - p["health"])/100,
            int(forecast == "Retreat"), int(forecast == "Guard"), int(move == "Lucy_Kick_Combo02_1_Root"),
            int(move == "Lucy_Kick_Combo03_1_Root"), int(move == "Thrust"), int(move == "Delayed"),
            min(n, 5)/5, min(len(reads), 5)/5, len(reads)/n, int(results[-1] == "Mikiri"),
            max(0, 1-(step-reads[-1])/400) if reads else 0, min(1, (step-ends[-1])/400)]


def paired(group):
    base = group["original"]
    active = base["step"] > 0
    case = {k: base[k] for k in (*PREFIX, "history", "policy", "variant")}
    outcomes = {}
    if active:
        require(all(base[a] == v for a, v in ALTERNATIVES.items()) and
                base["before"]["step"] == base["step"] and base["tell"] >= 5, "Unexpected candidates")
        forecast, evidence = base["forecast"], base["evidence"]
        require((forecast == "Unknown" and not evidence) or
                (forecast in ("Retreat", "Guard") and 3 <= len(evidence) <= 6 and
                 evidence == sorted(set(evidence)) and 0 < evidence[0] <= evidence[-1] < base["step"]),
                "Invalid forecast")
        case["x"] = features(base)
        require(len(base["history"]["ends"]) >= 1 + base["variant"] % 3, "Missing probe")
    for arm, run in group.items():
        require(all(run[k] == base[k] for k in (*PREFIX, "history")), "Different decision prefix")
        if not active:
            require(not run["actual"] and not run["ticks"] and not run["net120"] and not run["net60"] and
                    all(run[k] == base[k] for k in ("finalDemon", "finalPlayer")), "Skipped case diverged")
            continue
        choice = run["rankPick"] if arm == "reads" else arm
        require(choice in ARMS and run["actual"] == run["selected"] == run[choice], "Action not executed")
        before = run["before"]
        dealt = before["player"]["health"] - run["finalPlayer"]
        taken = before["demon"]["health"] - run["finalDemon"]
        require(run["net120"] == dealt - taken and run["damageTaken"] == taken and
                (run["ticks"] == 120 or 0 < run["ticks"] < 120 and min(run["finalPlayer"], run["finalDemon"]) == 0),
                "Inconsistent health or horizon")
        outcome = tuple(run[k] for k in ("net60", "net120", "ticks", "finalDemon", "finalPlayer",
                                         "strike", "response", "status", "specialInputs", "specialStarts"))
        require(outcomes.setdefault(run["actual"], outcome) == outcome, "Same move diverged")
    for k in ("net60", "net120", "strike"):
        case[k] = {a: group[a][k] for a in ARMS}
    if "reads" in group:
        actual = group["reads"]
        case.update(runtime=actual["rankPick"] or "original", runtimeGains=[actual["thrustGain"], actual["delayedGain"]])
    return case


def dataset(folder, evaluate=False):
    rows = []
    scripts, first, size = (NEW, 448, 24) if evaluate else (PROFILES, 368, 32)
    for response in STABLE + (CHANGES if evaluate else ()):
        data = read(folder / (response + ".json"))
        require(data["first"] == first and data["maxDelay"] == 12 and abs(data["delta"] - .02) < .00001,
                "Wrong experiment settings")
        groups = defaultdict(dict)
        for run in data["runs"]:
            group = groups[run["policy"], run["variant"]]
            require(run["arm"] not in group, "Repeated arm")
            group[run["arm"]] = run
        require(set(groups) == {(s, v) for s in scripts for v in range(first, first+size)}, "Missing match")
        for group in groups.values():
            require(set(group) == set(ARMS) | ({"reads"} if evaluate else set()), "Incomplete action set")
            rows.append(dict(preset=response, **paired(group)))
    return rows


def fit(rows, use_history=True):
    width = len(FEATURES) if use_history else 9
    active = [dict(r, x=r["x"][:width]) for r in rows if r["step"]]
    return dict(version=2, horizon=120, margin=1, penalty=8, features=FEATURES[:width], cases=len(rows),
                decisions=len(active), **{a: ridge(active, a, width) for a in OPTIONS})


def freeze(source, out):
    rows = dataset(source)
    out.mkdir(parents=True, exist_ok=True)
    for name, enabled in (("reads", True), ("masked", False)):
        write(out / (name + ".json"), fit(rows, enabled))
    print(len(rows), Counter((r["preset"], bool(r["step"])) for r in rows))
    print(Counter((r["preset"], len(r["history"]["ends"]), r["history"]["results"].count("Mikiri"))
                  for r in rows if r["step"]))


def choices(case, model, masked, legacy):
    if not case["step"]:
        return dict.fromkeys(("reads", "masked", "rule", "keep", "legacy", *ARMS), "original"), [0., 0.]
    history = case["history"]
    pick, gains = score(model, case)
    blind = score(masked, dict(case, x=case["x"][:9]))[0]
    prior = score(legacy, dict(case, x=vector(case)))[0] if case["forecast"] != "Unknown" else "original"
    recent = any(result == "Mikiri" and case["step"] - end <= 400
                 for result, end in zip(history["results"], history["ends"]))
    return dict(reads=pick, masked=blind, rule="delayed" if recent else "thrust", keep="original" if recent else "thrust",
                legacy=prior, original="original", thrust="thrust", delayed="delayed"), gains


def annotate(rows, model, masked, legacy):
    for row in rows:
        picks, gains = choices(row, model, masked, legacy)
        row.update(picks=picks, gains=gains)
        if "runtime" in row:
            require(row["runtime"] == picks["reads"], "Python/Unity choice mismatch")
            row["error"] = max(abs(a-b) for a, b in zip(row["runtimeGains"], gains, strict=True))
            require(row["error"] < .0001, "Python/Unity score mismatch")


def moves(row):
    return {k: row[a] for k, a in row["picks"].items()}


def summarize(rows):
    active = [r for r in rows if r["step"]]
    report = dict(groups=len(rows), active=len(active), forecasts=sum(r["forecast"] != "Unknown" for r in active),
                  withRead=sum("Mikiri" in r["history"]["results"] for r in active),
                  maxError=max((r.get("error", 0.) for r in rows), default=0.))
    report["chosen"] = dict(Counter(r["picks"]["reads"] for r in active))
    report["actualThrusts"] = {k: sum(moves(r)[k] == "Thrust" for r in active) for k in rows[0]["picks"]}
    report["counteredThrusts"] = sum(moves(r)["reads"] == "Thrust" and
                                     r["strike"][r["picks"]["reads"]] == "Mikiri" for r in active)
    report["differentFromMasked"] = sum(moves(r)["reads"] != moves(r)["masked"] for r in active)
    report["historySwitches"] = {}
    for name, tested in (("observed", [r for r in active if "Mikiri" in r["history"]["results"]]),
                         ("unobserved", [r for r in active if "Mikiri" not in r["history"]["results"]])):
        report["historySwitches"][name] = dict(n=len(tested),
            thrusts=sum(moves(r)["reads"] == "Thrust" for r in tested),
            maskedThrusts=sum(moves(r)["masked"] == "Thrust" for r in tested),
            stopped=sum(moves(r)["reads"] != "Thrust" and moves(r)["masked"] == "Thrust" for r in tested),
            added=sum(moves(r)["reads"] == "Thrust" and moves(r)["masked"] != "Thrust" for r in tested))
    # Report both gains and missed chances. The counterfactual is evaluated after selection only.
    away = [r for r in active if moves(r)["reads"] != "Thrust"]
    changes = [r["net120"][r["picks"]["reads"]] - r["net120"]["thrust"] for r in away]
    report["awayFromThrust"] = dict(n=len(away), better=sum(v > 0 for v in changes),
                                    worse=sum(v < 0 for v in changes), tied=changes.count(0))
    for horizon in ("net60", "net120"):
        results = {}
        for baseline in ("original", "thrust", "delayed", "rule", "keep", "masked", "legacy"):
            blocks = defaultdict(list)
            for r in rows:
                actual = r[horizon][r["picks"]["reads"]]
                blocks[r["variant"]].append(actual - r[horizon][r["picks"][baseline]])
            values = [v for b in blocks.values() for v in b]
            require(len({len(b) for b in blocks.values()}) == 1, "Unbalanced opening blocks")
            results[baseline] = dict(**interval([sum(b)/len(b) for b in blocks.values()]),
                                     blocks=len(blocks), total=sum(values), better=sum(v > 0 for v in values),
                                     worse=sum(v < 0 for v in values), tied=values.count(0))
        report[horizon] = results
    return report


def folds(rows):
    for policy in PROFILES:
        for fold in range(4):
            train = [r for r in rows if r["policy"] != policy and r["variant"] % 4 != fold]
            test = [r for r in rows if r["policy"] == policy and r["variant"] % 4 == fold]
            yield train, test


def legacy_model(out):
    model = read(out / "ranker.json")
    require(model["version"] == 1 and model["features"] == LEGACY_FEATURES, "Expected frozen v1 model")
    return model


def validate(source, out):
    rows, legacy = dataset(source), legacy_model(out)
    tested = []
    for train, test in folds(rows):
        annotate(test, fit(train), fit(train, False), legacy)
        tested.extend(test)
    require(len(tested) == len({(r["preset"], r["policy"], r["variant"]) for r in tested}) == len(rows),
            "Fold mismatch")
    report = summarize(tested)
    write(out / "validation.json", report)
    write(out / "validation-picks.json", tested)
    print(json.dumps(report["net120"]))


def evaluate(source, out):
    model, masked = read(out / "reads.json"), read(out / "masked.json")
    require(read(source / "reads.json") == model and model["features"] == FEATURES and
            masked["features"] == FEATURES[:9], "Unexpected model")
    rows = dataset(source, True)
    annotate(rows, model, masked, legacy_model(out))
    indexed = {(r["preset"], r["policy"], r["variant"]): r for r in rows}
    for r in rows:
        if r["preset"] in CHANGES:
            peer = indexed[{"learn": "ignore", "abandon": "read"}[r["preset"]], r["policy"], r["variant"]]
            require(all(r[k] == peer[k] for k in (*PREFIX, "history", "picks", "gains")),
                    "Switch script contaminated prefix")
    report = {}
    for name, scripts in (("stable", STABLE), ("switch", CHANGES), *((s, (s,)) for s in STABLE + CHANGES)):
        report[name] = summarize([r for r in rows if r["preset"] in scripts])
        summary = report[name]
        print(name, summary["active"], summary["actualThrusts"]["reads"], summary["counteredThrusts"],
              {b: v["mean"] for b, v in summary["net120"].items()})
    write(out / "holdout.json", report)
    write(out / "holdout-picks.json", rows)


def expired(row):
    h = row["history"]
    last = next((t for t, v in reversed(list(zip(h["ends"], h["results"]))) if v == "Mikiri"), None)
    return last is not None and row["step"] - last > 400


def audit_loop(source, out, expiry=False):
    models = {k: read(out / (k + ".json")) for k in ("reads", "masked")}
    arms = set(models) | ({"expiry"} if expiry else set())
    seeds = range(560, 576) if expiry else range(512, 524)
    groups = defaultdict(dict)
    following = []
    for line in (source / "loop.jsonl").read_text(encoding="utf-8-sig").splitlines():
        run = json.loads(line)
        key = run["script"], run["policy"], run["variant"]
        group = groups[key]
        arm = run["arm"]
        require(arm in arms and arm not in group, "Repeated loop")
        group[arm] = run
        prev = None
        for row in run["decisions"]:
            require((row["policy"], row["variant"], row["arm"]) == (key[1], key[2], arm) and
                    row["before"]["step"] == row["step"] <= run["steps"], "Invalid read step")
            x = features(row)
            selected = ("masked" if expired(row) else "reads") if arm == "expiry" else arm
            actual = []
            for name, m in models.items():
                choice, gains = score(m, dict(row, x=x[:len(m["features"])]))
                if name == selected:
                    require(choice == row["rankPick"] and row[choice] == row["selected"] == row["actual"]
                            and abs(gains[0] - row["thrustGain"]) < .0001
                            and abs(gains[1] - row["delayedGain"]) < .0001, "Loop score mismatch")
                actual.append(row[choice])
            if prev:
                require(prev["step"] < row["step"], "Nonmonotone decisions")
                if prev["actual"] == "Thrust" and prev["strike"] == "Mikiri":
                    h = row["history"]
                    require((prev["step"], "Mikiri") in zip(h["starts"], h["results"]), "Missing recent read")
                    following.append(dict(script=key[0], policy=key[1], variant=key[2], arm=arm, prior=prev["step"],
                                          next=row["step"], actual=row["actual"], original=row["original"],
                                          full=actual[0], masked=actual[1]))
            prev = row
    require(set(groups) == {(s, p, v) for s in STABLE+CHANGES for p in NEW for v in seeds},
            "Missing loop case")
    paired_runs = []
    for key, group in groups.items():
        require(set(group) == arms, "Missing policy")
        a, b = group["reads"], group["masked"]
        require(bool(a["decisions"]) == bool(b["decisions"]), "Unmatched first decision")
        if a["decisions"]:
            require(all(a["decisions"][0][k] == b["decisions"][0][k] for k in (*PREFIX, "history")),
                    "Unmatched starting state")
        margin = {k: obj["demonHp"] - obj["playerHp"] for k, obj in group.items()}
        pair = dict(script=key[0], policy=key[1], variant=key[2], gain=margin["reads"]-margin["masked"])
        if expiry:
            c = group["expiry"]
            require(bool(a["decisions"]) == bool(c["decisions"]), "Expiry missing first decision")
            if c["decisions"]:
                require(all(a["decisions"][0][k] == c["decisions"][0][k] for k in (*PREFIX, "history")),
                        "Expiry saw a different opening")
            pair.update(expiryVsFull=margin["expiry"]-margin["reads"],
                        expiryVsMasked=margin["expiry"]-margin["masked"],
                        switches=sum(expired(r) for r in c["decisions"]))
        paired_runs.append(pair)
    summary = {}
    for name, scripts in (("all", STABLE+CHANGES), ("stable", STABLE), ("switch", CHANGES),
                          *((s, (s,)) for s in STABLE+CHANGES)):
        sample = [r for r in paired_runs if r["script"] in scripts]
        selected = [r for r in following if r["script"] in scripts and r["arm"] == "reads"]
        actions = [r for key, g in groups.items() if key[0] in scripts for r in g["reads"]["decisions"]]
        summary[name] = dict(pairs=len(sample), decisions=len(actions),
            counters=sum(r["actual"] == "Thrust" and r["strike"] == "Mikiri" for r in actions),
            withNext=len(selected), changedMove=sum(r["actual"] != "Thrust" for r in selected),
            maskedWouldThrust=sum(r["actual"] != "Thrust" and r["masked"] == "Thrust" for r in selected),
            differentFromMasked=sum(r["actual"] != r["masked"] for r in selected),
            netVsMasked=interval([sum(r["gain"] for r in sample if r["variant"] == v) / (len(scripts)*len(NEW))
                                  for v in seeds]))
        if expiry:
            summary[name]["maskedCalls"] = sum(r["switches"] for r in sample)
            for field in ("expiryVsFull", "expiryVsMasked"):
                summary[name][field] = interval([sum(r[field] for r in sample if r["variant"] == v) /
                                                 (len(scripts)*len(NEW)) for v in seeds])
    write(out / ("expiry-report.json" if expiry else "loop-report.json"),
          dict(summary=summary, afterRead=following, pairs=paired_runs))
    print(summary["all"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stage", choices=("freeze", "validate", "evaluate", "loop", "expiry"))
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--legacy", type=Path)
    args = parser.parse_args()
    if args.stage == "freeze":
        if not args.legacy:
            parser.error("freeze requires --legacy with the previous ranker.json")
        freeze(args.source, args.out)
        write(args.out / "ranker.json", read(args.legacy))
    elif args.stage == "validate":
        validate(args.source, args.out)
    elif args.stage in ("loop", "expiry"):
        audit_loop(args.source, args.out, args.stage == "expiry")
    else:
        evaluate(args.source, args.out)
