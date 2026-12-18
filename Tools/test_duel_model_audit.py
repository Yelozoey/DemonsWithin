import json
import unittest
from duel_bait_pairs import compare
from duel_model_audit import evaluate_actions, verify_bait_feedback


class OutcomeTests(unittest.TestCase):
    def test_paired_attacks(self):
        rows = [dict(move="Quick", gap=2, lead=10, arm=k, verdict=v, retreat=0)
                for k, v in (("wait", "Hit"), ("short", "Hit"), ("extend", "Miss"))]
        self.assertEqual(compare(rows)["total"]["newMiss"], 1)
        for bad in (rows[:2], rows + rows, []):
            with self.assertRaises(ValueError):
                compare(bad)

    def test_rest_and_feedback(self):
        past = [dict(kind="bait_outcome", step=17, reason="Miss", basis="with_defense"),
                dict(kind="bait_rest", step=17, observedSeconds=1)]
        def request(last="MissWithDefense", choices=(), step=20):
            return dict(kind="request", contextJson=json.dumps(dict(toStep=step, toSeconds=2)),
                        modelContext=json.dumps(dict(playerStyle=dict(baitRestMs=3500, baitLast=last),
                            goals=[dict(goal="read_style", branches=choices)])))
        self.assertEqual(verify_bait_feedback(past + [request()])["rests"], 1)
        for invalid in (request("Miss"), request(choices=["bait_step"]), request(step=16),
                        dict(kind="style_executed", tactic="bait_step", observedSeconds=4)):
            with self.assertRaises(ValueError):
                verify_bait_feedback(past + [invalid])

    def test_same_plan_two_attacks_and_censored(self):
        actions = [[1, step, "punish_recovery", 0, 5] for step in (10, 20, 30, 40)]
        events = [dict(kind="outcome", step=t + 4, requestId=1, evidence=[t],
                       tactic="punish_recovery", reason=r)
                  for t, r in [(10, "Guarded"), (20, "Hit"), (30, "Interrupted")]]
        report = evaluate_actions(actions, events, [])
        self.assertEqual(report["hitRate"], .5)
        self.assertEqual(report["counter"]["pending"], 1)
        with self.assertRaises(ValueError):
            evaluate_actions(actions, events * 2, [])

    def test_new_player_opener_required(self):
        actions = [[3, 5, "bait_step", 0, 1]]
        event = dict(kind="bait_outcome", step=20, requestId=3, evidence=[5, 7],
                     tactic="bait_step", reason="Miss")
        starts = [["7", "player"]]
        self.assertEqual(evaluate_actions(actions, [event], starts)["whiffs"], 1)
        for wrong in (0, 5, 6, 21):
            with self.assertRaises(ValueError):
                evaluate_actions(actions, [dict(event, evidence=[5, wrong])], starts)
        for result in ("no_response", "superseded"):
            report = evaluate_actions(actions, [dict(event, evidence=[5, 0], reason=result)], [])
            self.assertEqual(report["whiffs"], 0)
            self.assertIsNone(report["hitRate"])
