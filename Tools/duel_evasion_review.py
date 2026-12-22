"""Compare actual bot evasions, including a second hit after a successful dodge.

Suite 89 runs paired policies in one process. For 85/90, pass two directories
from the same suite, first with DEMONS_PREVIOUS_DEFENSE=1, then without.
"""
import argparse
import csv
from collections import Counter, defaultdict
from pathlib import Path

from duel_move_review import read_json
from duel_stick_review import review


def require(ok, message):
    if not ok:
        raise ValueError(message)


def read(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))


def local(folder):
    keys, data = set(), {}
    for row in read(folder / "exchanges.csv"):
        mode = row["mode"]
        key = (row["script"], row["style"], row["gap"])
        require((mode, key) not in keys, f"duplicate {mode} {key}")
        keys.add((mode, key))
        counts = Counter({name: int(value) for name, value in row.items()
                          if name not in ("script", "mode", "style", "gap")})
        require(counts["perfect"] <= counts["dodges"] <= counts["attempts"] and
                counts["clean"] + counts["punished"] + counts["unfinished"] == counts["dodges"] and
                counts["counterHits"] <= counts["counter"] <= counts["perfect"], f"bad counters {key}")
        data.setdefault(mode, {})[key] = counts
    return data["before"], data["after"]


def check_forecasts(cues, rows):
    """Rebuild scheduled steps from earlier contacts, never from the next attack."""
    attacks = {r["step"]: r for r in rows if r["player"] and r["attack"]}
    applied = set()
    for cue in cues:
        bet, used, due, scheduled = (int(cue[k]) for k in ("committed", "applied", "expected", "scheduled"))
        require(0 < bet <= due, f"late forecast at {bet}")
        if cue["choice"] == "step" and used:
            require(used >= max(scheduled, bet) and used not in applied, f"invalid application at {used}")
            applied.add(used)
        if cue["trigger"] != "interval" or not scheduled:
            continue
        starts = [int(cue[k]) for k in ("first", "second", "third")]
        a, b, c = starts
        history = [attacks.get(t, {}) for t in starts]
        require(0 < a < b < c < bet and len({r.get("asset") for r in history}) == 1 and
                all(r.get("asset") and t < r["firstImpact"] < bet and
                    r["firstResult"] in ("Hit", "Dodged", "Guarded") for t, r in zip(starts, history)),
                f"{bet} needs three independent resolved contacts")
        delays = [r["firstImpact"] - t for t, r in zip(starts, history)]
        require(due == c + round((c - a) / 2) and 0 < delays[-1] <= 15 and
                all(abs(d - delays[-1]) <= 2 for d in delays) and
                scheduled == max(bet, due + delays[-1] - 5), f"changed schedule at {bet}")
    return applied


def measure(out, first, hits, last):
    out["dodges"] += 1
    if any(first < t <= first + 20 for t in hits):
        out["punished"] += 1
    elif last >= first + 20:
        out["clean"] += 1
    else:
        out["unfinished"] += 1


def trace_evasions(rows, trace, cues, out):
    """The action id is sampled before damage can cancel it in the same tick."""
    by_step = {int(s["step"]): s for s in trace}
    require(list(by_step) == list(range(1, len(trace) + 1)), "missing or duplicate steps")
    starts = {r["step"]: r["actorVersion"] for r in rows if not r["player"] and r["action"] == "闪避"}
    forecasts = check_forecasts(cues, rows)
    moves = {r["step"]: r for r in rows if not r["player"] and r["attack"]}
    hits, escaped, seen, perfect = set(), {}, {}, set()
    for t, frame in by_step.items():
        version = int(frame["dodgeVersion"])
        result = frame["pStrike"]
        if version and version not in seen:
            seen[version] = t
            require(starts.get(t) == version, f"unreported dodge #{version} at {t}")
            source = frame["defenseSource"]
            if source == "recognized":
                require(frame["recognized"] == "True" and 0 < int(frame["seenFrom"]) <= t - 8,
                        f"premature visual reaction at {t}")
                out["reactive"] += 1
            if source == "forecast":
                require(t in forecasts, f"missing precommitment at {t}")
                out["forecasts"] += 1
        if result == "Hit":
            hits.add(t)
        elif result == "Dodged":
            require(version > 0, f"missing dodge version at {t}")
            escaped.setdefault(version, t)
        if version and frame["perfect"] == "True":
            require(version in escaped, f"perfect without contact at {t}")
            perfect.add(version)
        source = frame["localAttack"]
        if source in ("perfect_reply", "opening_probe"):
            move = moves.get(t, {})
            require(move and move["originPlan"] == 0, f"invalid attack attribution at {t}")
            if source == "perfect_reply":
                prev = by_step.get(t - 1, {})
                require(prev.get("perfect") == "True" and int(prev["dodgeVersion"]) in perfect,
                        f"counter without perfect dodge at {t}")
                out["counter"] += 1
                out["counterHits"] += move["strike"] == "Hit"
            else:
                require(t >= 270 and not any(r["attack"] and r["step"] < t for r in rows), "invalid opening probe")
                out["probes"] += 1
    require({t: v for v, t in seen.items()} == starts, "dodge starts differ from report")
    require(forecasts <= starts.keys(), "forecast did not start a dodge")
    out["perfect"] = len(perfect)
    out["traced"] = 1
    for first in escaped.values():
        measure(out, first, hits, len(trace))


def live_row(rows, steps, trace=None, cues=()):
    dodges = [r["step"] for r in rows if not r["player"] and r["action"] == "闪避"]
    require(len(set(dodges)) == len(dodges), "duplicated dodge")
    out = Counter(attempts=len(dodges), answers=len(rows))
    exact = trace and "dodgeVersion" in trace[0]
    impacts = {}
    for r in rows:
        if not r["attack"]:
            continue
        out["player" if r["player"] else "enemy"] += 1
        out["received" if r["player"] else "damage"] += r["damage"]
        if r["player"] and not exact:
            require(r["impacts"] <= 2, "unlogged impacts require full step trace")
            for part in ("first", "second"):
                at = r[part + "Impact"]
                if at:
                    impacts[at] = r[part + "Result"]
    if exact:
        require(len(trace) == steps, "step count mismatch")
        trace_evasions(rows, trace, cues, out)
    else:
        # Compatibility for older 50 Hz records only. Keep this estimate
        # separate from measurements with a motor-side action id.
        out["estimated"] = 1
        hits = [t for t, result in impacts.items() if result == "Hit"]
        for at in dodges:
            first = min((t for t, result in impacts.items() if result == "Dodged" and at <= t < at + 14),
                        default=None)
            if first is not None:
                measure(out, first, hits, steps)
    return out


def live(folder):
    require(not review(folder), f"{folder.name} invalid movement/model report")
    data = {}
    frames, cues = defaultdict(list), defaultdict(list)
    for step in read(folder / "live-steps.csv"):
        frames[step["script"]].append(step)
    if (folder / "live-cues.csv").exists():
        for cue in read(folder / "live-cues.csv"):
            cues[cue["script"]].append(cue)
    for row in read(folder / "live.csv"):
        name = row["script"]
        moves = read_json(next((folder / name).glob("*.json")))["moves"]
        counts = live_row(moves, int(row["steps"]), frames[name], cues[name])
        require(counts["enemy"] == int(row["enemy"]) and counts["player"] == int(row["attacks"]),
                f"{name} attack count mismatch")
        require(counts["received"] == int(row["taken"]) and counts["damage"] == int(row["damage"]),
                f"{name} damage does not reconcile")
        data[name, row["ticks"]] = counts
    return data


def show(name, group):
    counts = sum(group.values(), Counter())
    attempts = counts["attempts"]
    def ratio(key):
        return f"{counts[key]}/{attempts} ({counts[key]/attempts:.1%})" if attempts else "0/0"
    print(name, len(group), "duels", "dodged", ratio("dodges"), "clean", ratio("clean"),
          "hit again", counts["punished"], "unresolved", counts["unfinished"],
          "starts", counts["enemy"], "player", counts["player"],
          "dealt", counts["damage"], "received", counts["received"])
    if counts["answers"]:
        print("complete answers", counts["answers"])
    if counts["estimated"]:
        print("estimated from legacy impact windows", counts["estimated"])
    else:
        print("perfect", counts["perfect"], "counter hits/started", counts["counterHits"], counts["counter"])
        if counts["traced"]:
            print("visually recognized", counts["reactive"], "predicted", counts["forecasts"],
                  "opening probes", counts["probes"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("before", type=Path)
    parser.add_argument("after", type=Path, nargs="?")
    args = parser.parse_args()
    if args.after is None and (args.before / "previous85").is_dir():
        for suffix in ("85", "90"):
            before = live(args.before / ("previous" + suffix))
            after = live(args.before / ("current" + suffix))
            require(len(before) == 12 and before.keys() == after.keys(), "incomplete or mismatched series")
            require(all(item["traced"] for group in (before, after) for item in group.values()),
                    "missing direct step data")
            show("previous" + suffix, before)
            show("current" + suffix, after)
        return
    if args.after is None:
        before, after = local(args.before)
    else:
        before, after = live(args.before), live(args.after)
    require(before.keys() == after.keys() and before, "mismatched scenarios or empty file")
    show("before", before)
    show("after", after)


if __name__ == "__main__":
    main()
