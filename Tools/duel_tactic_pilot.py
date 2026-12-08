"""Export randomized combo decisions and evaluate an offline tactical ranker."""

import argparse
from collections import Counter
import json
from pathlib import Path
import random
from statistics import fmean


ORIGINAL, CONTINUE = "original", "continue"
HANDOFF_MARGIN_HP = 1.0
FEATURES = (
    "bias", "distance", "cancel_frames_left", "combo_segment", "buffered",
    "health_margin", "posture_margin", "offered_circle", "opponent_committed", "opponent_strike_near",
)


def load_rows(source):
    rows = []
    matches = set()
    versions = set()
    inference = Counter()
    for path in sorted(source.glob("round-*-first.json")):
        match = json.loads(path.read_text(encoding="utf-8"))
        if match.get("intervention") != "preserve_combo_experimental":
            raise ValueError(f"Unexpected intervention protocol in {path.name}")
        identity = f'{match["match"]}-{match["seed"]}'
        if identity in matches or match["horizonSeconds"] <= 0 or match["maxHealth"] <= 0:
            raise ValueError(f"Invalid or duplicate trial identity in {path.name}")
        matches.add(identity)
        versions.add(match["policyVersion"])
        for side in ("left", "right"):
            inference.update(item["result"] for item in match[side + "Requests"])

        previous_end = -1
        for choice in match["choices"]:
            if (choice["step"] <= previous_end or choice["endStep"] < choice["step"] or
                choice["offered"] not in ("avoid", "circle") or choice["assigned"] not in (ORIGINAL, CONTINUE) or
                choice["assignmentProbability"] != .5 or
                (not choice["roundEnded"] and
                 choice["endTime"] - choice["time"] + .0002 < match["horizonSeconds"])):
                raise ValueError(f"Invalid or overlapping trial in {path.name} at step {choice['step']}")
            previous_end = choice["endStep"]
            rows.append({
                "match": identity, "policyVersion": match["policyVersion"], "delayedSide": match["delayedSide"],
                "side": choice["side"], "step": choice["step"], "endStep": choice["endStep"],
                "state": {name: choice[name] for name in (
                    "clip", "segment", "distance", "frame", "cancelFramesLeft", "buffered", "hp", "targetHp",
                    "posture", "targetPosture", "opponentPhase", "secondsToStrike", "offered",
                )} | {"maxHealth": match["maxHealth"]},
                "assignment": choice["assigned"], "propensity": choice["assignmentProbability"],
                "result": {
                    "dealt": choice["targetHp"] - choice["targetHpAfter"],
                    "taken": choice["hp"] - choice["hpAfter"],
                    "continued": choice["continued"], "firstTransition": choice.get("firstTransition") or "none",
                    "protectionFrames": choice["protectionFrames"],
                    "seconds": round(choice["endTime"] - choice["time"], 4), "roundEnded": choice["roundEnded"],
                },
            })
    if len(versions) != 1 or len({row["match"] for row in rows}) < 3:
        raise ValueError("Use at least three rounds with trial rows under the same policy rules")
    return rows, next(iter(versions)), dict(inference)


def features(state):
    strike = state["secondsToStrike"]
    return (
        1.0,
        min(3.0, state["distance"]) / 2,
        min(35.0, state["cancelFramesLeft"]) / 25,
        min(5, state["segment"]) / 3,
        float(state["buffered"]),
        (state["hp"] - state["targetHp"]) / state["maxHealth"],
        (state["posture"] - state["targetPosture"]) / 100,
        float(state["offered"] == "circle"),
        float(state["opponentPhase"] not in ("Ready", "Guard")),
        float(0 <= strike <= .5),
    )


def design(state, choice):
    base = features(state)
    sign = .5 if choice == CONTINUE else -.5
    return base + tuple(sign * value for value in base)


def reward(row):
    return row["result"]["dealt"] - row["result"]["taken"]


def least_squares(rows):
    size = 2 * len(FEATURES)
    normal = [[0.0] * (size + 1) for _ in range(size)]
    for i in range(size):
        normal[i][i] = .5 if i in (0, len(FEATURES)) else 8.0
    for row in rows:
        x, y = design(row["state"], row["assignment"]), reward(row)
        for i, feature in enumerate(x):
            for j, value in enumerate(x):
                normal[i][j] += feature * value
            normal[i][-1] += feature * y

    for i in range(size):
        pivot = max(range(i, size), key=lambda row: abs(normal[row][i]))
        normal[i], normal[pivot] = normal[pivot], normal[i]
        divisor = normal[i][i]
        normal[i] = [value / divisor for value in normal[i]]
        for j in range(size):
            if j != i:
                factor = normal[j][i]
                normal[j] = [value - factor * term for value, term in zip(normal[j], normal[i])]
    return [row[-1] for row in normal]


def predict(weights, state, choice):
    return sum(weight * value for weight, value in zip(weights, design(state, choice)))


def by_arm(rows):
    result = {}
    for arm in (ORIGINAL, CONTINUE):
        group = [row for row in rows if row["assignment"] == arm]
        result[arm] = {
            "n": len(group), "netHp": round(fmean(map(reward, group)), 3) if group else None,
            "continued": sum(row["result"]["continued"] for row in group),
            "firstTransitions": dict(Counter(row["result"]["firstTransition"] for row in group)),
        }
    return result


def incremental_reward(row, choice):
    if choice == ORIGINAL:
        return 0.0
    sign = 1 if row["assignment"] == CONTINUE else -1
    return sign * reward(row) / row["propensity"]


def clustered_estimate(group_rows):
    sums, counts = zip(*[(sum(group), len(group)) for group in group_rows])
    rng = random.Random(42)
    draws = []
    for _ in range(2000):
        pick = rng.choices(range(len(sums)), k=len(sums))
        draws.append(sum(sums[i] for i in pick) / sum(counts[i] for i in pick))
    draws.sort()
    return {"netHpPerDecision": round(sum(sums) / sum(counts), 3),
            "clusterBootstrap95": [round(draws[50], 3), round(draws[1949], 3)]}


def evaluate(rows):
    folds = []
    model_effects, always_effects = [], []
    errors, no_context_errors = [], []
    predictions = []
    groups = sorted({row["match"] for row in rows})
    for group in groups:
        train = [row for row in rows if row["match"] != group]
        test = [row for row in rows if row["match"] == group]
        weights = least_squares(train)
        baseline = by_arm(train)
        chosen, per_match, always_match = Counter(), [], []
        for row in test:
            values = {action: predict(weights, row["state"], action) for action in (ORIGINAL, CONTINUE)}
            choice = CONTINUE if values[CONTINUE] - values[ORIGINAL] >= HANDOFF_MARGIN_HP else ORIGINAL
            chosen[choice] += 1
            observed = row["assignment"]
            actual = reward(row)
            errors.append(abs(values[observed] - actual))
            arm_mean = baseline[observed]["netHp"]
            no_context_errors.append(abs((arm_mean if arm_mean is not None else fmean(map(reward, train))) - actual))
            per_match.append(incremental_reward(row, choice))
            always_match.append(incremental_reward(row, CONTINUE))
            predictions.append({"match": group, "step": row["step"], "picked": choice, "observed": observed,
                                "predictedNetHp": values, "actualNetHp": actual})
        folds.append({"heldOutMatch": group, "observations": len(test), "predictedChoices": dict(chosen),
                      "observedArms": by_arm(test)})
        model_effects.append(per_match)
        always_effects.append(always_match)
    return {
        "matches": len(groups), "decisions": len(rows), "horizon": "1.5 combat seconds or round end",
        "observedArms": by_arm(rows), "heldOutFactualMae": round(fmean(errors), 3),
        "heldOutMeanByActionMae": round(fmean(no_context_errors), 3),
        "rankerVsOriginalOffline": clustered_estimate(model_effects),
        "alwaysContinueVsOriginalOffline": clustered_estimate(always_effects), "folds": folds,
        "heldOutPredictions": predictions,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rounds", type=Path, required=True)
    parser.add_argument("--out-dir", type=Path, required=True)
    args = parser.parse_args()
    rows, version, inference = load_rows(args.rounds)
    report = evaluate(rows) | {"policyVersion": version, "inferenceResults": inference}
    args.out_dir.mkdir(parents=True, exist_ok=True)
    with (args.out_dir / "decisions.jsonl").open("w", encoding="utf-8") as file:
        for row in rows:
            file.write(json.dumps(row, ensure_ascii=False, allow_nan=False) + "\n")
    (args.out_dir / "evaluation.json").write_text(json.dumps(report, indent=2, allow_nan=False), encoding="utf-8")
    (args.out_dir / "policy.json").write_text(json.dumps({
        "scope": "offline_ground_combo_trial", "policyVersion": version, "features": FEATURES,
        "featureDesign": "state features followed by the same values times +0.5 for continue or -0.5 for original",
        "weights": [round(value, 8) for value in least_squares(rows)], "marginHp": HANDOFF_MARGIN_HP,
    }, indent=2, allow_nan=False), encoding="utf-8")
    print(json.dumps({key: value for key, value in report.items() if key not in ("folds", "heldOutPredictions")}))


if __name__ == "__main__":
    main()
