import json
import unittest

from duel_style_review import review


def example():
    options = ["echo_pair", "punish_recovery", "bait_step"]
    sample = {"previous": 41, "opener": 90, "second": 111, "form": "fist", "contact": "Hit", "ms": 420}
    context = {"groundPair": sample, "goals": [{"goal": "read_style", "branches": options}],
               "playerStyle": {"matches": 2, "favorite": "GroundChain", "followupVotes": 2},
               "observation": "Repeated fist combo, regular second move after 420 ms, on hit"}
    pair = dict(tactic="echo_pair", evidence=[41,90,111], remainingSeconds=1.32, opener="one", clip="two")
    events = [
        dict(kind="request", step=120, contextJson=json.dumps(dict(toStep=114,focusedStyle=True)),
             modelContext=json.dumps(context)),
        dict(kind="selected", step=132, goal="read_style", branches=options[:2]),
        dict(kind="strategy_applied", step=132),
        dict(kind="pair_opened", step=160, **pair),
        dict(kind="style_executed", step=160, tactic="echo_pair"),
        dict(kind="used", step=160, tactic="echo_pair"),
        dict(kind="pair_completed", step=181, **pair),
        dict(kind="used", step=181, tactic="echo_pair"),
    ]
    return dict(droppedPlayerStarts=0, droppedPredictions=0, droppedOpponentBehaviors=0, droppedModelEvents=0,
                droppedLaunches=0, droppedStrikes=0, fixedStepSeconds=.02, step=250,
                llm=[dict(requestId=7, **e) for e in events], launches=[], predictions=[], airEchoes=[],
                playerStarts=[dict(step=t, clip=("one","two")[i%2], segment=1+i%2, form="Fist")
                              for i,t in enumerate((20,41,90,111))],
                opponentBehaviors=[dict(step=160, planId=7, clip="one", source="LLM", segment=1),
                    dict(step=181, planId=7, clip="two", segment=2, reason="demonstrated_pair", exampleStep=111,
                         source="LLM", parentPlanId=7, branchState="started")],
                strikes=[dict(step=t, attacker="Player" if t<130 else "Demon", clip="two" if t>180 else "one",
                              result="Hit", lost=12) for t in (30,100,170,188)])


class GroundReplyReview(unittest.TestCase):
    def setUp(self):
        self.case = example()

    def test_two_moves(self):
        row, = review(self.case)
        self.assertEqual((111,160,181,420,12), tuple(row[k] for k in (
            "sourceSecond","pairOpener","pairSecond","replayMs","pairDamage")))

    def test_no_hit_claim_on_interruption(self):
        self.case["strikes"].pop()
        row, = review(self.case)
        self.assertEqual((row["pairSecond"],row["pairResult"],row["pairDamage"]),(181,"Unresolved",0))

    def test_prior_contact_changed(self):
        self.case["strikes"][1]["result"] = "Guarded"
        self.assertRaises(ValueError,review,self.case)

    def test_wrong_opener(self):
        self.case["playerStarts"][0]["clip"] = "other"
        self.assertRaises(ValueError,review,self.case)

    def test_wrong_style(self):
        self.case["playerStarts"][3]["form"] = "Sweep Kick"
        self.assertRaises(ValueError,review,self.case)

    def test_unknown_action(self):
        self.case["playerStarts"].pop()
        self.assertRaises(ValueError,review,self.case)

    def test_future_window(self):
        self.case["llm"][0]["contextJson"] = json.dumps(dict(toStep=110,focusedStyle=True))
        self.assertRaises(ValueError,review,self.case)

    def test_ambiguous_origin(self):
        self.case["llm"][6]["evidence"] = [42,90,111]
        self.assertRaises(ValueError,review,self.case)

    def test_new_plan(self):
        self.case["opponentBehaviors"][1]["parentPlanId"] = 8
        self.assertRaises(ValueError,review,self.case)

    def test_late_execution(self):
        self.case["llm"][6]["step"] += 1
        self.case["opponentBehaviors"][1]["step"] += 1
        self.assertRaises(ValueError,review,self.case)

    def test_claimed_before_activation(self):
        self.case["llm"][2]["step"] = 161
        self.assertRaises(ValueError,review,self.case)

    def test_local_branch_is_not_model_execution(self):
        self.case["opponentBehaviors"][1].update(source="Local", planId=0)
        self.assertRaises(ValueError,review,self.case)

    def test_expired(self):
        self.case["llm"][6]["remainingSeconds"] = 0
        self.assertRaises(ValueError,review,self.case)

    def test_changed_contact(self):
        self.case["strikes"][2]["result"] = "Guarded"
        self.assertRaises(ValueError,review,self.case)

    def test_cancelled_but_locally_followed(self):
        self.case["llm"][6].update(kind="pair_cancelled",reason="different_contact")
        self.case["llm"].pop()
        self.case["opponentBehaviors"][1].update(source="Local",reason="learned_followup",planId=0)
        row, = review(self.case)
        self.assertEqual((row["pairOpener"],row["pairSecond"],row["pairDamage"]),(160,0,0))

    def test_incomplete_recording(self):
        self.case["droppedPlayerStarts"] = 1
        self.assertRaises(ValueError,review,self.case)

    def test_wrong_elapsed_ms(self):
        self.case["fixedStepSeconds"] = .01
        self.assertRaises(ValueError,review,self.case)

    def test_two_plans_cannot_claim_one_observation(self):
        self.case["llm"].extend([dict(e, requestId=8) for e in self.case["llm"]])
        self.case["opponentBehaviors"].extend([dict(e,planId=8,parentPlanId=8)
                                               for e in self.case["opponentBehaviors"]])
        self.assertRaises(ValueError,review,self.case)

