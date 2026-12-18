"""Audit ground phrases from actual move starts, independently of keypresses."""
from duel_defense_review import check

FORMS = {"fist": "Fist", "snap": "Snap Kick", "spin": "Spin Kick", "sweep": "Sweep Kick"}


def _one(items, description, **attrs):
    found = [x for x in items if all(x.get(k) == v for k, v in attrs.items())]
    check(len(found) == 1, f"Expected one {description}, got {len(found)} ({attrs})")
    return found[0]


def _contact(strikes, actor, clip, start, end):
    """Match the fighter's treatment of multiple contact windows on one move."""
    result = ""
    for hit in strikes:
        if hit["attacker"] != actor or hit["clip"] != clip or not start <= hit["step"] < end:
            continue
        if result != "Hit" or hit["result"] in ("Parried", "Mikiri"):
            result = hit["result"]
    return result


def pair_columns():
    return dict(form="", previous=0, sourceOpener=0, sourceSecond=0, sourceMs=0, sourceContact="",
                pairOpener=0, pairSecond=0, replayMs=0, pairResult="", cancelled="", pairDamage=0,
                openerChoice="", pairChecks="", lastCheck="")


def audit_phrase(record, request, window, context, events, row, spent):
    offer = context["goals"][0]["branches"]
    check(("echo_pair" in offer) == ("groundPair" in context), "Choice without evidence or hidden ground offer")
    if "groundPair" not in context:
        return
    check(record.get("droppedPlayerStarts") == 0, "Missing or incomplete player start history")
    pair = context["groundPair"]
    form = FORMS.get(pair["form"])
    previous, first, second = pair["previous"], pair["opener"], pair["second"]
    check(form and 0 < previous < first < second <= window["toStep"] <= request["step"],
          "Ground demonstration from the future or missing its earlier example")
    check(context["playerStyle"].get("followupVotes", 0) >= 2 and
          context["playerStyle"].get("favorite") == "GroundChain", "Missing ground preference")
    dt = record["fixedStepSeconds"]
    check(abs((second - first) * dt * 1000 - pair["ms"]) <= .51, "Incorrect visible link delay")
    moves = record["playerStarts"]
    opener = _one(moves, "demonstrated opener", step=first, segment=1, form=form)
    link = _one(moves, "demonstrated link", step=second, segment=2, form=form)
    old = _one(moves, "matching second move", step=previous, segment=2, clip=link["clip"], form=form)
    index = moves.index(old)
    check(index > 0 and moves[index-1]["clip"] == opener["clip"] and moves[index-1]["segment"] == 1 and
          moves[index-1]["step"] < previous and moves.index(link) == moves.index(opener) + 1,
          "Missing one of the two visible sequences")
    strikes = record["strikes"]
    for start, end in ((moves[index-1]["step"], previous), (first, second)):
        contact = _contact(strikes, "Player", opener["clip"], start, end)
        check(contact in ("Hit", "Guarded") and (end != second or contact == pair["contact"]),
              "Bad player contact history")
    check(not any(m["segment"] == 2 and m["clip"] != link["clip"] and previous < m["step"] <= window["toStep"]
                  for m in moves), "Changed sequence offered as current")
    row.update(form=pair["form"], previous=previous, sourceOpener=first, sourceSecond=second,
               sourceMs=pair["ms"], sourceContact=contact)
    rid = request["requestId"]
    row["pairChecks"] = "|".join(e["reason"] for e in events if
                                 e["kind"] == "action_window" and e["tactic"] == "echo_pair")
    row["lastCheck"] = next((e.get("basis","") for e in events if
                             e["kind"] == "action_not_started" and e["tactic"] == "echo_pair"), "")
    markers = [e for e in events if e["kind"] in ("pair_opened","pair_completed","pair_cancelled")]
    if not markers:
        check("echo_pair" not in row["used"], "Used pair without a start")
        return
    check(len(markers) == 2 and markers[0]["kind"] == "pair_opened" and
          markers[1]["kind"] in ("pair_completed","pair_cancelled"), "Incomplete or duplicated ground plan")
    started, finished = markers
    begin, at = started["step"], finished["step"]
    check(0 < row["activated"] <= begin <= at and "echo_pair" in (row["primary"],row["backup"]) and
          started["remainingSeconds"] > 0, "Plan was unavailable when the imitation began")
    check(second not in spent, "One demonstration spent more than once")
    spent.add(second)
    for event in markers:
        check(event["tactic"] == "echo_pair" and event["evidence"] == [previous, first, second] and
              event["opener"] == opener["clip"] and event["clip"] == link["clip"], "Swapped demonstration")
    actions = record["opponentBehaviors"]
    _one(actions, "actual mirrored opener", step=begin, segment=1, source="LLM", planId=rid, clip=opener["clip"])
    _one(events, "model-directed start", kind="style_executed", step=begin, tactic="echo_pair")
    row["pairOpener"] = begin
    row["openerChoice"] = started.get("before") or "unmeasured"
    replies = [a for a in actions if a.get("reason") == "demonstrated_pair" and
               a.get("branchState") == "started" and a["planId"] == rid]
    if finished["kind"] == "pair_cancelled":
        check(finished.get("reason") and not replies, "Canceled pair also counted as played")
        row["cancelled"] = finished["reason"]
        return
    check(finished["remainingSeconds"] > 0 and at - begin == second - first,
          "Expired plan or replay interval diverged")
    check(_contact(strikes, "Demon", opener["clip"], begin, at) == contact, "Different contact before link")
    _one(replies, "completed ground reply", step=at, segment=2, source="LLM", parentPlanId=rid,
         exampleStep=second, clip=link["clip"])
    end = min([a["step"] for a in actions if a["step"] > at and a.get("clip") and
               a.get("branchState") != "selected"] + [record["step"] + 1])
    row.update(pairSecond=at, replayMs=round((at-begin) * dt * 1000),
               pairResult=_contact(strikes, "Demon", link["clip"], at, end) or "Unresolved",
               pairDamage=sum(s.get("lost", 0) for s in strikes if s["attacker"] == "Demon" and
                              s["clip"] == link["clip"] and at <= s["step"] < end))

