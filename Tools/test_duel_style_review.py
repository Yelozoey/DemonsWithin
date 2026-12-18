import json
import unittest

from duel_style_review import review
from duel_prediction_forks import compare


def sample():
    pair = ["guard_echo","step_on_beat"]
    context = {
        "goals":[{"goal":"read_style","branches":pair}],
        "playerStyle":{"matches":3, "airHits":2, "airExample":160, "repeats":3, "periodMs":2000},
        "observation":"Repeated launch then 1 air hit, fixed beat",
    }
    launch, link = "launch-A", "quick-B"
    events = [
        {"kind":"request", "step":271, "contextJson":json.dumps({"toStep":270, "focusedStyle":True}),
         "modelContext":json.dumps(context)},
        {"kind":"selected", "step":290, "goal":"read_style", "branches":pair},
        {"kind":"strategy_applied", "step":300},
        {"kind":"style_executed", "step":376, "tactic":"guard_echo", "evidence":[0,260], "remainingSeconds":1.48},
        {"kind":"used","step":376,"tactic":"guard_echo"},
    ]
    p = {"first":60,"second":160,"third":260,"committed":354,"applied":356,"actual":360,"contact":369,
         "outcome":"covered","choice":"guard","reserved":1,"result":"Guarded","clip":launch,
         "answer":376,"answerPlan":1,"answerClip":launch,"answerContact":385,"answerResult":"Hit","airExample":160}
    launches = [dict(start=i,end=i+9,lifted=True,clip=launch,result="Hit") for i in (60,160,260)]
    return dict(droppedPredictions=0,droppedModelEvents=0,droppedOpponentBehaviors=0,droppedLaunches=0,
                droppedStrikes=0,llm=[dict(e,requestId=1) for e in events], predictions=[p],launches=launches,
                airEchoes=[dict(example=192,opener=376,start=408,hit=423,result="Hit",clip=link)],
                opponentBehaviors=[dict(step=376,planId=1,source="LLM",clip=launch,segment=1),
                                   dict(step=408,parentPlanId=1,clip=link,branchState="started")],
                strikes=[
                    dict(step=169,attacker="Player",clip=launch,space="GroundLaunch",result="Hit"),
                    dict(step=207,attacker="Player",clip=link,space="Air",result="Hit"),
                    dict(step=369,attacker="Player",clip=launch,space="GroundLaunch",result="Guarded"),
                    dict(step=385,attacker="Demon",clip=launch,space="GroundLaunch",result="Hit"),
                    dict(step=423,attacker="Demon",clip=link,space="Air",result="Hit"),
                ])


class StyleAudit(unittest.TestCase):
    def setUp(self):
        self.data = sample()
        self.p = self.data["predictions"][0]

    def test_full_sequence(self):
        row, = review(self.data)
        self.assertEqual((160,354,369,376,385,1),tuple(row[k] for k in (
            "example","reserved","block","answer","contact","hits")))

    def test_no_response_to_delay(self):
        self.p.update(answerPlan=0,actual=0,contact=0,result="None",outcome="no_contact")
        self.data["llm"] = self.data["llm"][:3]
        row, = review(self.data)
        self.assertEqual((354,0,0),(row["reserved"],row["block"],row["answer"]))

    def test_selected_only(self):
        self.data["predictions"].clear()
        self.data["llm"] = self.data["llm"][:2]
        row, = review(self.data)
        self.assertEqual((290,0,0),(row["selected"],row["activated"],row["answer"]))

    def test_no_counter_without_guard(self):
        self.p.update(outcome="changed",result="Hit")
        self.assertRaises(ValueError,review,self.data)

    def test_no_stale_answer(self):
        self.data["llm"][3]["remainingSeconds"]=0
        self.assertRaises(ValueError,review,self.data)

    def test_dive_needs_a_confirmed_landing(self):
        request = self.data["llm"][0]
        model = json.loads(request["modelContext"])
        model["playerStyle"].update(airHits=3, dive=True)
        request["modelContext"] = json.dumps(model)
        strike = dict(step=236, attacker="Player", clip="AirDiveLanding",
                      space="Ground", action="AirDive", result="Hit")
        self.data["strikes"].insert(2, strike)
        self.assertEqual(len(review(self.data)), 1)
        for patch in (dict(result="Miss"), dict(action="Quick"), dict(attacker="Demon"),
                      dict(step=262), dict(step=200), dict(space="Air")):
            self.data["strikes"][2] = {**strike, **patch}
            with self.subTest(patch=patch), self.assertRaises(ValueError):
                review(self.data)

    def test_an_extra_hit_of_the_same_motion_is_not_a_link(self):
        self.data["strikes"][1].update(window=1)
        self.assertRaises(ValueError, review, self.data)

    def test_landing_retains_the_parent_even_when_combo_counter_resets(self):
        request = self.data["llm"][0]
        study = json.loads(request["modelContext"])
        study["playerStyle"].update(airHits=3, dive=True)
        request["modelContext"] = json.dumps(study)
        landing = dict(clip="AirDiveLanding", action="AirDive", space="Ground", result="Hit")
        self.data["strikes"].insert(2, dict(landing, step=236, attacker="Player"))
        self.data["strikes"].append(dict(landing, step=476, attacker="Demon"))
        self.data["airEchoes"][0].update(originalLaunch=160, ordinal=2, previous=376)
        self.data["opponentBehaviors"][1].update(segment=2, exampleStep=192)
        self.data["airEchoes"].append(dict(example=234, opener=376, originalLaunch=160,
            start=474, previous=408, hit=476, ordinal=3, result="Hit", clip="AirDiveLanding",
            diveStart=437, exampleDive=210))
        record = dict(step=474, parentPlanId=1, clip="Lucy_Air_Kick_7_End_Root",
                      segment=3, exampleStep=234, actionAsset="AirDiveLanding", branchState="started")
        self.data["opponentBehaviors"].append(record)
        row, = review(self.data)
        self.assertEqual((2, 2), (row["links"], row["hits"]))
        for patch in (dict(segment=1), dict(parentPlanId=0), dict(actionAsset="AirDive"),
                      dict(exampleStep=160), dict(branchState="reserved")):
            self.data["opponentBehaviors"][-1] = {**record, **patch}
            with self.subTest(patch=patch), self.assertRaises(ValueError):
                review(self.data)
        self.data["opponentBehaviors"][-1] = record
        self.data["airEchoes"][-1]["originalLaunch"] = 60
        self.assertRaises(ValueError, review, self.data)

    def test_no_later_demonstration(self):
        self.p["airExample"]=260
        self.assertRaises(ValueError,review,self.data)

    def test_no_future_link(self):
        self.data["airEchoes"][0]["example"]=319
        self.assertRaises(ValueError,review,self.data)

    def test_no_lost_parent(self):
        self.data["opponentBehaviors"][1]["parentPlanId"]=9
        self.assertRaises(ValueError,review,self.data)

    def test_no_air_link_if_first_tap_missed(self):
        self.data["strikes"][1]["result"]="Miss"
        self.assertRaises(ValueError,review,self.data)

    def test_no_imaginary_hit(self):
        self.data["strikes"].pop()
        self.assertRaises(ValueError,review,self.data)

    def test_no_unoffered_action(self):
        self.data["llm"][1]["branches"]=["guard_echo","unoffered"]
        self.assertRaises(ValueError,review,self.data)

    def test_no_double_primary(self):
        self.data["llm"][1]["branches"]=["guard_echo"]*2
        self.assertRaises(ValueError,review,self.data)

    def test_no_retroactive_decision(self):
        self.data["llm"][2]["step"]=357
        self.assertRaises(ValueError,review,self.data)

    def test_no_input_payload(self):
        question=self.data["llm"][0]
        context=json.loads(question["modelContext"])
        question["modelContext"]=json.dumps(dict(context, key="V"))
        self.assertRaises(ValueError,review,self.data)

    def test_reject_truncated_events(self):
        self.data["droppedModelEvents"]=1
        self.assertRaises(ValueError,review,self.data)


class FootworkAudit(unittest.TestCase):
    def setUp(self):
        self.data = sample()
        self.p = self.data["predictions"][0]
        self.p.update(plan=1, choice="step", reserved=0, answerPlan=0, answer=0, answerContact=0,
                      expected=360, applied=363, result="Dodged")
        self.events = self.data["llm"]
        self.events[1]["branches"].reverse()
        self.events.insert(2, dict(step=290, kind="queued", requestId=1))
        self.events.insert(4, dict(step=300, kind="forecast_promoted", requestId=1, tactic="step_on_beat"))
        for e in self.events[-2:]:
            e.update(step=363, tactic="step_on_beat")
        self.data["airEchoes"] = []
        self.data["opponentBehaviors"] = [dict(step=363, source="LLM", planId=1, move="avoid")]
        self.data["strikes"] = self.data["strikes"][:3]
        self.data["strikes"][-1].update(window=0, result="Dodged")

    def fork_data(self, applied=356):
        self.data.update(step=413, fixedStepSeconds=.02, rulesVersion="fair", droppedPlayerStarts=0,
                         playerStarts=[dict(segment=1, step=t, clip="launch-A") for t in (60,160,260,360)])
        self.p.update(trigger="interval", side=1, applied=applied)
        for event in self.events[-2:]:
            event.update(step=applied)
        self.data["opponentBehaviors"][0]["step"]=applied
        self.events[0]["contextJson"]=json.dumps(dict(toStep=270, focusedStyle=True, style=dict(periodMs=2000)))
        for i, launch in enumerate(self.data["launches"]):
            launch.update(version=i+1, recognized=0, threat=0, defense=0, before="Ready", knockout=False)
            if i!=1:
                self.data["strikes"].append(dict(step=launch["end"], attacker="Player", space="GroundLaunch",
                                                 result="Hit", clip=launch["clip"]))
        self.data["strikes"].sort(key=lambda r:r["step"])
        return self.data

    def test_matching_prefix_and_side_is_not_identical_context(self):
        match=self.fork_data()
        a=compare(match,3)
        model=json.loads(self.events[0]["modelContext"])
        model["playerStyle"]["openerCm"]=82
        self.events[0]["modelContext"]=json.dumps(model)
        b=compare(match,3)
        self.assertTrue(a["claim"])
        self.assertEqual(a["claim"],b["claim"])
        self.assertNotEqual(a["modelInput"],b["modelInput"])
        self.assertEqual("Dodged",b["result"])

    def test_changing_sides_splits_the_group(self):
        match=self.fork_data()
        a=compare(match,3)
        self.p["side"]=-1
        b=compare(match,3)
        self.assertEqual(a["prefix"],b["prefix"])
        self.assertNotEqual(a["claim"],b["claim"])

    def test_step_after_start_is_not_a_matched_execution(self):
        self.assertFalse(compare(self.fork_data(363),3)["claim"])

    def test_missing_input_health_blocks_a_match(self):
        match=self.fork_data()
        match["droppedPlayerStarts"]=1
        self.assertRaisesRegex(ValueError,"Incomplete",compare,match,3)

    def test_prediction_needs_the_observed_action(self):
        match=self.fork_data()
        match["playerStarts"][1]["clip"]="thrust"
        self.assertRaisesRegex(ValueError,"sequence",compare,match,3)

    def test_newer_distance_cannot_replace_earlier_rhythm(self):
        match=self.fork_data()
        self.events[0]["contextJson"]=json.dumps(dict(toStep=270, focusedStyle=True, style=dict(periodMs=3000)))
        self.assertRaisesRegex(ValueError,"period",compare,match,3)

    def test_decided_before_and_played_after_landing(self):
        row, = review(self.data)
        self.assertEqual((290, 300, 354, 363, 0),
                         tuple(row[k] for k in ("queued", "promoted", "stepBooked", "stepStarted", "answer")))

    def test_no_credit_for_an_unavailable_step(self):
        self.p.update(applied=0, actual=0, outcome="unavailable", contact=0, result="None")
        self.assertRaises(ValueError, review, self.data)
        del self.events[-2:]
        self.data["opponentBehaviors"].clear()
        row, = review(self.data)
        self.assertEqual((354, 0), (row["stepBooked"], row["stepStarted"]))

    def test_new_round_buffers_disclose_truncation(self):
        for key in ("droppedAirEchoes", "droppedPersonalityEvents"):
            with self.subTest(field=key):
                self.assertRaisesRegex(ValueError, key, review, dict(self.data, **{key: 1}))

    def test_no_promotion_after_action(self):
        self.events[4]["step"] = 364
        self.assertRaises(ValueError, review, self.data)

    def test_no_reactive_upgrade(self):
        self.data["opponentBehaviors"][0]["move"] = "fight_avoid"
        self.assertRaises(ValueError, review, self.data)

    def test_no_credit_for_local_step(self):
        self.data["opponentBehaviors"][0]["source"] = "Local"
        self.assertRaises(ValueError, review, self.data)

    def test_no_new_evidence_after_dispatch(self):
        self.p["third"] = 275
        self.assertRaises(ValueError, review, self.data)

    def test_no_credit_for_wrong_result(self):
        self.p["result"] = "Hit"
        self.assertRaises(ValueError, review, self.data)


if __name__ == "__main__":
    unittest.main()
