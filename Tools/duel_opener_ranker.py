"""Train and audit an editor-only ranker on matched, legal opener interventions."""
import argparse
import hashlib
import json
import math
from collections import Counter, defaultdict
from pathlib import Path
from statistics import mean

from duel_payoff import ARMS, PREFIX, PROFILES, pair_runs
from duel_value import HISTORY, check_cases, choose, estimate, interval

FEATURES = ["bias", "retreat", "kick2", "kick3", "delayed", "thrust", "distance",
            "healthMargin", "evidenceCount", "historySpan", "sinceLast", "retreatDistance"]
OPTIONS = ("thrust", "delayed")
ALTERNATIVES = {"thrust": "Thrust", "delayed": "Delayed"}
NEW = ("double", "feint", "mirrorFlip", "noisy")
MARGIN = 1.0


def require(condition, message):
    if not condition:
        raise ValueError(message)


def write(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2, allow_nan=False), encoding="utf-8")


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def vector(run):
    # Only fields present at the decision. No policy, RNG, response, end state or intervention arm.
    before, evidence = run["before"], run["evidence"]
    player, demon = before["player"], before["demon"]
    d = math.hypot(*(player["position"][k] - demon["position"][k] for k in ("x", "z"))) - 1.5
    retreat = int(run["forecast"] == "Retreat")
    move = run["original"]
    x = [1, retreat, int(move == "Lucy_Kick_Combo02_1_Root"), int(move == "Lucy_Kick_Combo03_1_Root"),
         int(move == "Delayed"), int(move == "Thrust"), d,
         (demon["health"] - player["health"]) / 100, (len(evidence) - 3) / 3,
         (evidence[-1] - evidence[0]) / 600, (run["step"] - evidence[-1]) / 200, retreat * d]
    require(len(x) == len(FEATURES) and all(map(math.isfinite, x)), "Invalid feature vector")
    return x


def paired(data):
    runs = [r for r in data["runs"] if r["arm"] in ARMS]
    originals = {(r["policy"], r["variant"]): r for r in runs if r["arm"] == "original"}
    rows = list(pair_runs(runs))
    for row in rows:
        base = originals[row["policy"], row["variant"]]
        row["x"] = None
        if row["step"]:
            require(all(base[k] == v for k, v in ALTERNATIVES.items()), "Candidate mapping changed")
            row["x"] = vector(base)
    return rows


def dataset(root):
    cases, sources = [], []
    for file, first, counter, delay in HISTORY:
        path = root / file
        data = read(path)
        require(all(r["arm"] in ARMS for r in data["runs"]), "Extra training arm")
        rows = paired(data)
        check_cases(data, rows, first, counter, delay)
        sources.append(dict(file=file, sha256=hashlib.sha256(path.read_bytes()).hexdigest(),
                            cases=len(rows), active=sum(bool(r["step"]) for r in rows)))
        cases.extend(rows)
    require(len({(r["policy"], r["variant"]) for r in cases}) == len(cases), "Repeated match")
    return cases, sources


def audit_data(root, out):
    cases, sources = dataset(root)
    out.mkdir(parents=True, exist_ok=True)
    write(out / "sources.json", sources)
    with (out / "decisions.jsonl").open("w", encoding="utf-8") as dest:
        for row in cases:
            print(json.dumps(row, allow_nan=False), file=dest)
    print(json.dumps(sources))


def ridge(rows, arm, width=len(FEATURES)):
    # Paired HP gain, excluding aliases of the original. Fixed L2 penalty, intercept unpenalized.
    a = [[0.] * (width + 1) for _ in range(width)]
    for i in range(1, width):
        a[i][i] = 8.
    for r in rows:
        if not r["step"] or r["original"] == ALTERNATIVES[arm]:
            continue
        x = r["x"]
        gain = r["net120"][arm] - r["net120"]["original"]
        for i, v in enumerate(x):
            for j, w in enumerate(x):
                a[i][j] += v * w
            a[i][-1] += v * gain
    require(a[0][0] >= 8, "Too few distinct switches")
    for i in range(width):
        pivot = max(range(i, width), key=lambda j: abs(a[j][i]))
        a[i], a[pivot] = a[pivot], a[i]
        scale = a[i][i]
        require(abs(scale) > 1e-10, "Singular model")
        a[i] = [v / scale for v in a[i]]
        for j in range(width):
            if j != i:
                factor = a[j][i]
                a[j] = [v - factor * w for v, w in zip(a[j], a[i])]
    return [row[-1] for row in a]


def fit(rows):
    return dict(version=1, scope="editor_opener_ranker", horizon=120, features=FEATURES,
                margin=MARGIN, penalty=8, decisions=sum(bool(r["step"]) for r in rows),
                examples={a: sum(bool(r["step"]) and r["original"] != ALTERNATIVES[a] for r in rows)
                          for a in OPTIONS}, **{a: ridge(rows, a) for a in OPTIONS})


def score(model, row):
    if not row["step"]:
        return "original", [0., 0.]
    gains = [0. if row["original"] == ALTERNATIVES[a] else
             sum(x * w for x, w in zip(row["x"], model[a], strict=True)) for a in OPTIONS]
    return (OPTIONS[gains.index(max(gains))] if max(gains) >= model["margin"] else "original"), gains


def freeze(root, out):
    audit_data(root, out)
    cases, _ = dataset(root)
    model = fit(cases)
    write(out / "ranker.json", model)
    write(out / "table.json", estimate(cases))
    print(model)


def annotate(row, model, table):
    pick, gains = score(model, row)
    lookup = choose(table, row["original"], row["forecast"]) if row["step"] else "original"
    for key in ("net60", "net120", "taken"):
        row[key]["ranker"] = row[key][pick]
        row[key]["table"] = row[key][lookup]
    row.update(pick=pick, gains=gains, lookup=lookup)


def summarize(rows):
    active = [r for r in rows if r["step"]]
    result = dict(cases=len(rows), active=len(active), picks=dict(Counter(r["pick"] for r in active)))
    for key in ("net60", "net120"):
        result[key] = {}
        for base in (*ARMS, "table"):
            blocks = defaultdict(list)
            for r in rows:
                blocks[r["variant"]].append(r[key]["ranker"] - r[key][base])
            diff = [value for block in blocks.values() for value in block]
            stats = interval([mean(v) for v in blocks.values()])
            stats.update(better=sum(x > 0 for x in diff), worse=sum(x < 0 for x in diff),
                         tied=diff.count(0), total=sum(diff), blocks=len(blocks))
            result[key][base] = stats
    return result


def splits(rows):
    # Interleave seed blocks within each cohort. A test script AND all its test seeds
    # are absent from training, including the other arms of those same openings.
    for policy in PROFILES:
        for fold in range(4):
            test = [r for r in rows if r["policy"] == policy and r["variant"] % 4 == fold]
            train = [r for r in rows if r["policy"] != policy and r["variant"] % 4 != fold]
            yield policy, fold, train, test


def validate(root, out):
    rows, _ = dataset(root)
    tested, folds = [], []
    for policy, fold, train, test in splits(rows):
        model = fit(train)
        table = estimate(train)
        for row in test:
            annotate(row, model, table)
        tested.extend(test)
        folds.append(dict(heldOut=policy, seedFold=fold, trained=model["decisions"],
                          cases=len(test), decisions=sum(bool(r["step"]) for r in test)))
    require(len(tested) == len(rows) == len({(r["variant"], r["policy"]) for r in tested}), "Fold overlap")
    report = dict(total=summarize(tested), byOpponent={p: summarize([r for r in tested if r["policy"] == p])
                                                     for p in PROFILES}, folds=folds)
    write(out / "validation.json", report)
    write(out / "validation-picks.json", tested)
    print(json.dumps(report["total"]))


def verify_run(group, row):
    pick, actual = row["pick"], group["ranker"]
    expected = group[pick]
    for field in (*PREFIX, "actual", "selected", "net60", "net120", "ticks", "finalPlayer", "finalDemon",
                  "status", "response", "counterStarts", "counterInputs", "damageTaken"):
        require(expected[field] == actual[field], f"Unity diverged from paired action in {field}")
    if not row["step"]:
        require(not actual["rankPick"], "Ranked an ineligible state")
        return 0.
    require(actual["rankPick"] == pick, "Unity and Python chose different actions")
    error = max(abs(v - actual[k]) for v, k in zip(row["gains"], ("thrustGain", "delayedGain")))
    require(error < .0001, "Unity and Python scores diverged")
    return error


def fresh(folder, out, stress=False):
    model = read(out / "ranker.json")
    require(model == read(folder / "ranker.json"), "Changed model")
    first = 304 if stress else 240
    name = "stress" if stress else "holdout"
    table = read(out / "table.json")
    tested, errors, cohorts = [], [], {}
    for counter, file in ((False, "payoff.json"), (True, "counter.json")):
        data = read(folder / file)
        require(data["counter"] == counter and data["first"] == first and data["maxDelay"] == 12
                and abs(data["delta"] - .02) < .00001, "Test cohort mismatch")
        groups = defaultdict(dict)
        for run in data["runs"]:
            group = groups[run["policy"], run["variant"]]
            require(run["arm"] not in group, "Duplicate test arm")
            group[run["arm"]] = run
        require(set(groups) == {(p, v) for p in NEW for v in range(first, first + 32)}
                and all(set(g) == {*ARMS, "ranker"} for g in groups.values()), "Incomplete holdout")
        rows = paired(data)
        for row in rows:
            row["counter"] = counter
            annotate(row, model, table)
            group = groups[row["policy"], row["variant"]]
            errors.append(verify_run(group, row))
            if stress:
                actual = group["ranker"]
                for key in ("specialInputs", "specialStarts", "strike"):
                    require(actual[key] == group[row["pick"]][key], "Counter execution mismatch")
                require(0 <= actual["specialStarts"] <= actual["specialInputs"], "Impossible input count")
                row.update(inputs=actual["specialInputs"], starts=actual["specialStarts"],
                           strike=actual["strike"], actual=actual["actual"])
        cohorts[file] = summarize(rows)
        tested.extend(rows)
    report = dict(total=summarize(tested), cohorts=cohorts, maxScoreError=max(errors),
                  byOpponent={p: summarize([r for r in tested if r["policy"] == p]) for p in NEW})
    report["beatsAllAt120"] = all(v["low"] > 0 for v in report["total"]["net120"].values())
    if stress:
        chosen = [r for r in tested if r["step"] and r["actual"] == "Thrust"]
        report["reactions"] = dict(allInputs=sum(r["inputs"] for r in tested),
                                   allStarts=sum(r["starts"] for r in tested),
                                   thrustOpeners=len(chosen), openerVerdicts=dict(Counter(r["strike"] for r in chosen)))
    write(out / (name + ".json"), report)
    write(out / (name + "-picks.json"), tested)
    print(json.dumps(report["total"]))
    print("Maximum score difference", report["maxScoreError"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stage", choices=["freeze", "validate", "fresh", "stress"])
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    if args.stage == "stress":
        fresh(args.source, args.out, stress=True)
    else:
        {"freeze": freeze, "validate": validate, "fresh": fresh}[args.stage](args.source, args.out)
