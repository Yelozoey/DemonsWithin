"""Mutation tests for independent move, timing, outcome and profile evidence."""
import json
import unittest

from duel_move_review import verify, verify_pair_feedback


def sample():
    options = [
        dict(label="连击架防", reply="连段压制，架防", tactic="cover_string"),
        dict(label="连击侧闪", reply="连段压制，侧闪", tactic="leave_string"),
    ]

    def row(i, step, player, clip):
        answer = dict(complete=True, reason="stop", inputTokens=90, outputTokens=10, elapsedMs=200,
                      waitingMs=10, roundTripMs=190, text=json.dumps(options[0]["reply"]))
        return dict(id=i, step=step, actorVersion=i, player=player, attack=True, asset=clip,
                    fromStep=1, distanceCm=120, observation="相距120厘米", receivedAt=step + 10,
                    appliedAt=0, usedAt=0, contactAt=0, used="", options=options, selection=options[0],
                    answer=answer, originPlan=0, parentPlan=0, damage=10, linkedAttacks=0, linkedDamage=0)

    first, second = row(1, 10, True, "p"), row(2, 41, False, "d")
    first.update(appliedAt=36, usedAt=41, contactAt=52, used="cover_string", linkedAttacks=1, linkedDamage=10)
    second.update(originPlan=1)
    portrait = dict(selected="试探", statements=["试探", "出招少"], openers=1, twoOrMore=0, threeOrMore=0,
                    launches=0, pursuits=0, dives=0, liftChances=0, groundChances=0, groundStops=0,
                    groundFollows=0, answer=dict(complete=True, reason="stop", text='"试探"'))
    report = dict(moves=[first, second], playerAttacks=1, demonAttacks=1, complete=2, valid=2, inTime=2,
                  adopted=1, executed=1, portrait=portrait)
    match = dict(mirror=dict(playerStarts=1, playerOpeners=1, demonStarts=1), playerStarts=[dict(step=10)],
                 opponentBehaviors=[dict(step=41, actionAsset="d", segment=1, planId=1, parentPlanId=0)],
                 strikes=[dict(step=21, attacker="Player", clip="p", lost=10),
                          dict(step=52, attacker="Demon", clip="d", lost=10)],
                 launches=[], sequences=[], llm=[dict(kind="request", requestId=r["id"], step=r["step"],
                                                     distanceMetres=1.2) for r in report["moves"]])
    return report, match


class TestMoveReview(unittest.TestCase):
    def test_wait_uses_two_historical_examples_without_a_current_second_input(self):
        match=dict(strikes=[dict(step=152,attacker="Player",clip="f",result="Hit")],
                   playerStarts=[dict(step=t,clip=a,form="Fist",segment=s)
                                 for t,a,s in [(10,"f",1),(40,"g",2),(61,"f",1),(92,"g",2),(130,"f",1)]])
        current=dict(player=True,attack=True,segment=1,asset="f",step=130,appliedAt=145,usedAt=179,
                     strike="Hit",resolvedAt=152,selection=dict(tactic="echo_pair"),
                     pairWaitFrom=158,pairWaitLast=168,pairPrevious=40,pairExampleStart=61,pairExampleEnd=92)
        self.assertFalse(verify_pair_feedback([current],match))
        for key,value in (("pairPrevious",0),("pairExampleStart",130),("pairExampleEnd",161),("asset","g"),
                          ("resolvedAt",158),("usedAt",163),("pairWaitLast",179),("pairWaitFrom",155)):
            self.assertTrue(verify_pair_feedback([dict(current,**{key:value})],match),key)

    def test_two_counters_are_two_exchanges_even_if_the_second_interrupts_on_start(self):
        rows=[]
        match=dict(strikes=[],playerStarts=[])
        for i,t in enumerate((10,220,390)):
            key = len(rows)+1
            entry=dict(id=key,player=True,attack=True,step=t,segment=1,asset="a",
                       observation="",distanceCm=248,voluntaryStops=0,openingNumber=i+1)
            rows.append(entry)
            match["playerStarts"].append(dict(step=t,form="Spin Kick",segment=1))
            if i==2:
                entry.update(pairBreak=6,priorBreak=3,observation="最近两次都被对手第二招打断。")
                break
            entry.update(usedAt=t+36,used="echo_pair")
            rows.append(dict(entry,id=key+1,asset="b",segment=2,step=t+23,usedAt=0,used=""))
            rows.append(dict(entry,id=key+2,step=t+36,player=False,strike="Interrupted",
                             resolvedAt=t+36,damage=0,originPlan=key,interruptedBy=key+1))
            match["strikes"].append(dict(step=t+36,attacker="Player",clip="b",result="Hit",lost=9))
        self.assertFalse(verify_pair_feedback(rows,match))
        for index,key,wrong in [(6,"priorBreak",6),(6,"priorBreak",0),(5,"interruptedBy",2),
                                (6,"voluntaryStops",1),(2,"openingNumber",2),(2,"asset","other"),
                                (2,"resolvedAt",45),(3,"distanceCm",310),(0,"used","mirror_opener")]:
            value = rows[index][key]
            rows[index][key]=wrong
            self.assertTrue(verify_pair_feedback(rows,match),key)
            rows[index][key]=value
        rows[-1].update(used="punish_recovery",usedAt=405)
        rows.append(dict(id=8,player=False,attack=True,step=405,asset="d",originPlan=7,
                         strike="Hit",segment=1,resolvedAt=415,damage=17,voluntaryStops=0,openingNumber=3))
        match["strikes"].append(dict(step=415,attacker="Demon",clip="d",result="Hit",lost=17))
        rows.append(dict(rows[6],id=9,step=416,attack=False,usedAt=0,used="",counterProof=8,
                         observation=rows[6]["observation"]+"改等收招反击后打中了。"))
        self.assertFalse(verify_pair_feedback(rows,match))
        for index,k,bad in [(8,"counterProof",0),(8,"step",415),(7,"damage",13),
                            (6,"usedAt",401),(7,"openingNumber",1),(7,"originPlan",3)]:
            before=rows[index][k]
            rows[index][k]=bad
            self.assertTrue(verify_pair_feedback(rows,match),k)
            rows[index][k]=before

    def test_interrupted_imitation_requires_an_actual_prior_second_hit(self):
        def actor(t,s,gap=259):
            return dict(player=True,attack=True,step=t,segment=s,asset=str(s),distanceCm=gap,
                        openingNumber=1,observation="")
        rows=[dict(actor(10,1),usedAt=61,used="echo_pair"),actor(58,2),
              dict(player=False,attack=True,step=61,segment=1,asset="1",damage=0,openingNumber=1,
                   interruptedBy=2,strike="Interrupted",resolvedAt=72,originPlan=1,observation=""),
              dict(actor(185,1),openingNumber=2,pairBreak=3,observation="对手用第二招打断了我。")]
        match=dict(strikes=[dict(step=72,attacker="Player",clip="2",result="Hit",lost=6)],
                   playerStarts=[dict(step=t,form="Spin Kick",segment=1) for t in (10,185)])
        self.assertFalse(verify_pair_feedback(rows,match))
        for obj,key,wrong in [(rows[0],"usedAt",0),(rows[1],"segment",1),(rows[2],"resolvedAt",185),
                              (rows[3],"distanceCm",125),(rows[3],"pairBreak",0),
                              (match["strikes"][0],"lost",0),(match["strikes"][0],"step",71)]:
            original=obj[key]
            obj[key]=wrong
            self.assertTrue(verify_pair_feedback(rows,match),key)
            obj[key]=original

    def setUp(self):
        self.report, self.match = sample()
        self.first, self.second = self.report["moves"]

    def check_error(self, phrase):
        _, errors = verify(self.report, self.match)
        self.assertTrue(any(phrase in v for v in errors), errors)

    def test_reference(self):
        stats, errors = verify(self.report, self.match)
        self.assertEqual(errors, [])
        self.assertEqual((2, 1, 1), (stats["complete"], stats["adopted"], stats["executed"]))

    def test_style_bookends_only_count_openers(self):
        self.match["playerStarts"][0].update(form="Snap Kick", segment=1)
        self.report["portrait"].update(firstStyle=1, lastStyle=1, firstStreak=1, lastStreak=1,
                                       switches=0, lastChangeStep=0)
        self.assertFalse(verify(self.report, self.match)[1])
        self.report["portrait"]["firstStyle"] = 0
        self.check_error("unsupported chronology")

    def test_range_comparison_cannot_reuse_first_sample(self):
        self.match["playerStarts"][0].update(form="Fist",segment=1)
        self.report["portrait"].update(firstStyle=0, lastStyle=0, firstStreak=1, lastStreak=1,
            switches=0, lastChangeStep=0, openingCentimetres=[self.first["distanceCm"]],rangeChange=0)
        self.assertFalse(verify(self.report, self.match)[1])
        self.report["portrait"]["rangeChange"]=4
        self.check_error("unsupported spacing change")

    def test_unobserved_distance_is_rejected(self):
        self.match["playerStarts"][0].update(form="Fist", segment=1)
        self.report["portrait"].update(firstStyle=0, lastStyle=0, firstStreak=1, lastStreak=1,
            switches=0, lastChangeStep=0, openingCentimetres=[0], rangeChange=0)
        self.check_error("unsupported opener distances")

    def test_opening_and_end_not_lost(self):
        self.report["moves"].pop()
        self.report.update(complete=1, valid=1, inTime=1, demonAttacks=0)
        self.check_error("unanswered combat starts")
        self.check_error("request identifiers")

    def test_stop_is_required(self):
        self.first["answer"]["reason"] = "length"
        self.check_error("incomplete")

    def test_partial_text_not_valid(self):
        self.second["answer"]["text"] = '"连段'
        self.check_error("mismatched")

    def test_unoffered_action_not_valid(self):
        self.second["answer"]["text"] = '"后撤"'
        self.check_error("mismatched")

    def test_late_reply_can_be_complete(self):
        self.second["answer"].update(elapsedMs=4000, roundTripMs=3990)
        self.report["inTime"] = 1
        stats, errors = verify(self.report, self.match)
        self.assertEqual(errors, [])
        self.assertEqual((2, 1), (stats["valid"], stats["over3s"]))

    def test_stale_adoption_fails(self):
        self.first["polledMs"] = 3020
        self.check_error("stale")
        self.first["polledMs"] = 0
        self.first["appliedAt"] = self.first["step"] + 150
        self.check_error("stale")

    def test_recovery_is_not_real_time(self):
        self.second["recovered"] = True
        self.report.update(inTime=1, recovered=1)
        stats, errors = verify(self.report, self.match)
        self.assertEqual([], errors)
        self.assertEqual((1, 2, 1), (stats["recovered"], stats["valid"], stats["inTime"]))
        self.second["appliedAt"] = 60
        self.check_error("archived action")

    def test_execution_is_bound_to_original_example(self):
        self.first.update(step=95, receivedAt=100, appliedAt=102, usedAt=140, contactAt=146)
        self.second.update(step=140, receivedAt=145, exampleStep=48)
        self.match["llm"][0]["step"], self.match["llm"][1]["step"] = 95, 140
        self.match["playerStarts"][0]["step"] = 95
        self.match["opponentBehaviors"][0]["step"] = 140
        self.match["strikes"][0]["step"], self.match["strikes"][1]["step"] = 105, 146
        line = dict(previous=4, opener=48, finish=90, begin=15, stop=35, gait="Walk",
                    direction="Left", end="stop", clip="d", actions=[], links=[])
        attempt = dict(owner=1, example=48, previous=4, begin=107, rest=127, opener=140, pause=13,
                       direction="Left", gait="Walk", travel=20, actualMovement=19, started=1)
        self.first["sequence"] = attempt
        self.match.update(sequences=[line], sequenceReplies=[attempt])
        self.assertEqual(verify(self.report, self.match)[1], [])
        line["finish"] = 98
        self.check_error("future sequence")
        attempt["rest"] += 1
        self.check_error("execution rhythm")
        self.second["exampleStep"] = 4
        self.check_error("unverified continuation")

    def test_distance_must_match_actual(self):
        self.first.update(distanceCm=0, observation="相距0厘米")
        self.check_error("distance")

    def test_execution_requires_independent_record(self):
        self.match["opponentBehaviors"][0]["branchState"] = "selected"
        self.check_error("execution trace")

    def test_forbid_self_credit(self):
        self.second.update(parentPlan=2)
        self.check_error("invalid plan owner")

    def test_child_and_total_must_match(self):
        self.match["opponentBehaviors"][0].update(planId=0, parentPlanId=1)
        self.check_error("different execution")
        self.second.update(damage=111)
        self.check_error("strike damage")
        self.check_error("incorrect plan total")

    def test_multiple_impacts_one_start(self):
        self.match["strikes"][-1]["lost"] = 3
        self.match["strikes"].append(dict(step=56, attacker="Demon", clip="d", lost=7))
        self.assertEqual(verify(self.report, self.match)[1], [])

    def test_unsupported_claim(self):
        self.report["portrait"].update(selected="出招少")
        self.check_error("unsupported portrait")

    def test_unsupported_air_link(self):
        self.report["portrait"].update(launches=1, pursuits=1, liftChances=0)
        self.check_error("air opportunity count")
        self.check_error("independent lift evidence")

    def test_interrupted_is_not_stopping(self):
        self.report["portrait"].update(groundInterrupted=1, groundStops=1, groundChances=1)
        self.check_error("ground opportunity count")

    def test_unsupported_steps(self):
        self.report["portrait"].update(strideExamples=2, strideLength=1, stridePauseMs=260,
                                       strideDirection="左移")
        self.check_error("unsupported footwork")


if __name__ == "__main__":
    unittest.main()
