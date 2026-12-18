"""Verify the chain from a completed demonstration to a model-directed answer.

Works on local round JSON. An offered choice, a selection, a booking, a guard, a
started attack and a connected hit are different observations, even on one step.
"""
import argparse
import csv
import json
from pathlib import Path

from duel_defense_review import check, forecast_audit
from duel_pair_review import audit_phrase, pair_columns


def _one(events, meaning, **match):
    found = [row for row in events if all(row.get(k) == v for k, v in match.items())]
    check(len(found) == 1, f"Expected one {meaning}, got {len(found)} ({match})")
    return found[0]


def _check_timing(record, events, row):
    """A sidestep may be decided while landing. Only a started clip counts."""
    action = "step_on_beat"
    rid = row["plan"]
    pending = [p for p in record.get("predictions", []) if p.get("plan") == rid]
    used = [e for e in events if e["kind"] == "used" and e.get("tactic") == action]
    promoted = [e for e in events if e["kind"] == "forecast_promoted"]
    if promoted:
        check(len(promoted) == 1 and 0 < row["queued"] <= row["promoted"] == row["activated"]
              and row["primary"] in ("guard_echo", action) and promoted[0]["tactic"] == row["primary"],
              "Promotion without queued primary")
    check(len(pending) <= 1, "Reused sidestep plan")
    if not pending:
        check(not used, "Sidestep without prior commitment")
        return
    p = pending[0]
    check(p["choice"] == "step" and not p.get("reserved") and not p.get("answerPlan")
          and row["primary"] == action and 0 < row["activated"] <= p["committed"],
          "Invalid sidestep booking")
    check(p["third"] <= row["request"] and
          (not p.get("expected") or p["committed"] <= p["expected"]), "Later example or late sidestep")
    row.update(stepBooked=p["committed"], stepStarted=p["applied"], actual=p["actual"],
               outcome=p["outcome"], stepResult=p.get("result", ""))
    if not p["applied"]:
        check(not used, "Unavailable sidestep counted as executed")
        return
    at = p["applied"]
    check(len(used) == 1 and used[0]["step"] == at, "Sidestep credit at wrong time")
    proof = _one(events, "sidestep decision", step=at, kind="style_executed", tactic=action)
    check(proof["remainingSeconds"] > 0 and 0 < proof["evidence"][-1] < p["committed"],
          "Expired sidestep or future evidence")
    _one(record["opponentBehaviors"], "ordinary sidestep", step=at, source="LLM", planId=rid, move="avoid")
    if p["contact"]:
        _one(record["strikes"], "sidestep contact", step=p["contact"], attacker="Player",
             result=p["result"], window=0)


def review(record):
    for field in ("droppedPredictions", "droppedModelEvents", "droppedOpponentBehaviors",
                  "droppedLaunches", "droppedStrikes"):
        check(record.get(field) == 0, "Incomplete history: " + field)
    for field in ("droppedAirEchoes", "droppedPersonalityEvents"):
        check(record.get(field, 0) == 0, "Incomplete history: " + field)
    forecast_audit(record)
    events = record.get("llm") or []
    actions = record.get("opponentBehaviors") or []
    strikes = record.get("strikes") or []
    launches = record.get("launches") or []
    rows = []
    spent = set()
    for request in events:
        if request["kind"] != "request":
            continue
        rid = request["requestId"]
        window = json.loads(request["contextJson"])
        if not window.get("focusedStyle"):
            continue
        check(window["toStep"] <= request["step"], "Request saw a future window")
        context = json.loads(request["modelContext"])
        required = {"goals","playerStyle","observation"}
        check(required <= set(context) <= required | {"groundPair"}, "Unexpected fields in style payload")
        style = context["playerStyle"]
        offered = _one(context["goals"], "style question", goal="read_style")["branches"]
        check(len(offered) == len(set(offered)) >= 2, "Malformed offer")
        check(style["matches"] >= 2, "Too few live samples for specialist")
        if "guard_echo" in offered:
            check(style["airHits"] > 0 and style["repeats"] >= 2 and
                  (style["periodMs"] > 0 or style["returnFrom"]), "Forecast without a pattern")
            original = _one(launches, "demonstrated lift", start=style["airExample"])
            check(original["lifted"] and original["result"] == "Hit" and original["end"] < request["step"],
                  "Unconfirmed demonstration")
            # At least the claimed number of confirmed player hits must occur before
            # the following lift or request, whichever happened first.
            end = min([x["start"] for x in launches if x["start"] > original["start"]] + [request["step"]])
            # The dive's airborne animation does not deal damage. Its dedicated
            # landing strike is a ground action. No other ground hit can prove it.
            landed = [s for s in strikes if original["start"] <= s["step"] < end and
                      s["attacker"] == "Player" and s["result"] == "Hit"]
            confirmed = [s for s in landed if s["space"] in ("Air", "GroundLaunch")
                         and s.get("window", 0) == 0 and s.get("action") != "AirDive"]
            if style.get("dive"):
                drop = _one(landed, "confirmed dive landing", action="AirDive", space="Ground")
                check(confirmed and max(s["step"] for s in confirmed) < drop["step"],
                      "Dive landed before the last air hit")
                confirmed.append(drop)
            check(len(confirmed) >= style["airHits"], "Model saw follow-ups that did not hit")
        local = [e for e in events if e["requestId"] == rid]
        row = dict(plan=rid, request=request["step"], example=style.get("airExample",0),
                   observation=context.get("observation",""), primary="", backup="", selected=0,
                   activated=0, reserved=0, applied=0, actual=0, outcome="", block=0,
                   answer=0, contact=0, result="", links=0, hits=0, used="", reason="",
                   queued=0, promoted=0, stepBooked=0, stepStarted=0, stepResult="")
        rows.append(row)
        row.update(pair_columns())
        for event in local:
            kind = event["kind"]
            if kind == "selected":
                branches = event["branches"]
                check(event.get("goal") == "read_style" and not row["selected"] and
                      len(branches) == len(set(branches)) == 2 and set(branches) <= set(offered),
                      "Invalid or duplicate primary/backup")
                row.update(primary=branches[0], backup=branches[1], selected=event["step"])
            elif kind == "queued":
                check(0 < row["selected"] <= event["step"] and not row["queued"], "Bad queue entry")
                row["queued"] = event["step"]
            elif kind == "forecast_promoted":
                row["promoted"] = event["step"]
            elif kind == "strategy_applied":
                check(0 < row["selected"] <= event["step"] and not row["activated"], "Bad activation")
                row["activated"] = event["step"]
            elif kind == "used":
                check(row["activated"] and event["tactic"] in (row["primary"],row["backup"]),
                      "Execution outside the selected plan")
                row["used"] += ("|" if row["used"] else "") + event["tactic"]
            elif kind in ("rejected","timeout","expired","discarded"):
                row["reason"] = event.get("reason","")
        audit_phrase(record, request, window, context, local, row, spent)
        _check_timing(record, local, row)
        bookings = [v for v in record.get("predictions",[]) if v.get("reserved") == rid]
        check(len(bookings) <= 1, "Reused reservation")
        if not bookings:
            check("guard_echo" not in row["used"], "Guard answer without a reservation")
            continue
        p = bookings[0]
        check(row["primary"] == "guard_echo" and p["choice"] == "guard" and
              0 < row["activated"] <= p["committed"], "Reservation before activation")
        check(not p["actual"] or p["committed"] <= p["actual"], "Late prediction")
        row.update(reserved=p["committed"],applied=p["applied"],actual=p["actual"],outcome=p["outcome"])
        if p["result"] == "Guarded":
            row["block"] = p["contact"]
        if not p.get("answerPlan"):
            check("guard_echo" not in row["used"], "Provisional booking counted as an answer")
            continue
        check(p["answerPlan"] == rid and row["used"].split("|").count("guard_echo") == 1,
              "Unmatched guard answer")
        check(p["outcome"] == "covered" and 0 < p["applied"] <= row["block"] < p["answer"] and
              0 < p["actual"] <= row["block"], "Answer without a prior guarded prediction")
        check(p["airExample"] == row["example"] and p["clip"] == p["answerClip"] == original["clip"],
              "Switched the lesson after the model selected it")
        _one(strikes,"blocked opener",attacker="Player",result="Guarded",step=row["block"],clip=p["clip"])
        _one(actions,"real answer",step=p["answer"],planId=rid,source="LLM",clip=p["answerClip"],segment=1)
        evidence = _one(local,"model execution",step=p["answer"],kind="style_executed",tactic="guard_echo")
        check(evidence["remainingSeconds"] > 0 and 0 < evidence["evidence"][-1] < row["reserved"],
              "Expired plan or later example")
        row.update(answer=p["answer"], contact=p["answerContact"],result=p["answerResult"])
        if p["answerContact"]:
            check(p["answerContact"] >= p["answer"], "Contact before start")
            _one(strikes,"reply contact",step=p["answerContact"],attacker="Demon",
                 clip=p["answerClip"],result=p["answerResult"])
        links = [e for e in record.get("airEchoes",[]) if e["opener"] == p["answer"]]
        for link in links:
            check(original["start"] < link["example"] < request["step"] <= p["answer"] < link["start"],
                  "Follow-up not known when selected")
            actual_link = _one(actions, "local continuation", step=link["start"],
                               parentPlanId=rid, branchState="started")
            check((actual_link.get("actionAsset") or actual_link["clip"]) == link["clip"],
                  "Local continuation used a different action")
            if "originalLaunch" in link:
                check(link["originalLaunch"] == original["start"] and
                      actual_link["segment"] == link["ordinal"] and actual_link["exampleStep"] == link["example"],
                      "Follow-up changed example or chain segment")
            check(any(s["clip"] == link["clip"] and s["attacker"] == "Player" and
                      s["result"] == "Hit" and link["example"] <= s["step"] < end for s in confirmed),
                  "Copied an unconfirmed link")
            row["links"] += 1
            if link["result"] == "Hit":
                _one(strikes,"echo contact", step=link["hit"],attacker="Demon",
                     clip=link["clip"],result="Hit")
                row["hits"] += 1
    counted = {r["plan"] for r in rows if r["answer"]}
    reported = {p["answerPlan"] for p in record.get("predictions",[]) if p.get("answerPlan")}
    check(counted == reported, "Missing originating model question")
    actual = {(r["plan"],r["pairOpener"]) for r in rows if r["pairOpener"]}
    claimed = {(e["requestId"],e["step"]) for e in events if e["kind"] == "pair_opened"}
    check(actual == claimed, "Missing originating pair question")
    return rows


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("files",nargs="+",type=Path)
    parser.add_argument("--csv",type=Path)
    args = parser.parse_args()
    table = []
    for path in args.files:
        rows = review(json.loads(path.read_text(encoding="utf-8-sig")))
        name = path.parent.parent.name if path.name == "round.json" else path.stem
        summary = {"run":name, "focused":len(rows)}
        for key in ("selected","queued","promoted","activated","reserved","block","answer","stepBooked","stepStarted"):
            summary[key] = sum(bool(row[key]) for row in rows)
        summary.update(replyHits=sum(r["result"] == "Hit" for r in rows),
                       linkedHits=sum(r["hits"] for r in rows))
        summary.update(pairExamples=len({r["sourceSecond"] for r in rows if r["sourceSecond"]}),
                       pairStarts=sum(bool(r["pairOpener"]) for r in rows),
                       pairsPlayed=sum(bool(r["pairSecond"]) for r in rows),
                       pairHits=sum(r["pairResult"] == "Hit" for r in rows))
        print(json.dumps(summary,ensure_ascii=False))
        table.extend({"run":name, **r} for r in rows)
    if args.csv and table:
        with args.csv.open("w",newline="",encoding="utf-8-sig") as dest:
            writer=csv.DictWriter(dest,fieldnames=list(table[0]))
            writer.writeheader()
            writer.writerows(table)


if __name__ == "__main__":
    main()
