import sys
from pathlib import Path
import unittest

sys.path.insert(0,str(Path(__file__).parent/"DuelLearning"))
from field_score import cases, decision_flow, p95


class FieldScoreTests(unittest.TestCase):
    def setUp(self):
        self.rows=[["quick:burst3","a","","base"],["quick:burst3","b","model","f"*64],
                   ["idle:foot2","b","model","f"*64],["idle:foot2","a","","base"]]

    def test_replacing_used_plan_is_not_a_missed_action(self):
        plan = dict(selection=dict(tactic="cover_string"), receivedAt=12, appliedAt=12,
                    usedAt=17, used="cover_string", verdict="New move read")
        result = decision_flow([plan, dict(plan, usedAt=0, used="", interruption="Hit reaction"),
                                dict(plan, appliedAt=0, usedAt=0, used="", verdict="Newer move read")])
        counts = {"used": 1, "notApplied": 1, "appliedOnly": 1}
        self.assertEqual(result["stages"], counts)
        self.assertEqual(result["tactics"]["cover_string"], counts)
        self.assertEqual(result["reasons"], {"notApplied": {"Newer move read": 1},
                                              "appliedOnly": {"Hit reaction": 1}})

    def test_no_unknown_cause_is_assumed_to_be_timeout(self):
        row = dict(selection=dict(tactic="observe_only"), receivedAt=0, appliedAt=0, usedAt=0)
        self.assertEqual(decision_flow([row])["reasons"]["notApplied"], {"unknown": 1})

    def test_only_chosen_tactic_after_model_reply_can_count(self):
        row = dict(selection=dict(tactic="bait_step"), receivedAt=9, appliedAt=12, usedAt=16, used="bait_step")
        for bad in (dict(used="cover_string"), dict(usedAt=11), dict(appliedAt=0),
                    dict(appliedAt=8), dict(receivedAt=0), dict(usedAt=-1)):
            with self.assertRaises(ValueError):
                decision_flow([dict(row, **bad)])

    def test_weights_order_independent(self):
        group=cases(dict(cases=self.rows))
        self.assertEqual(group["a"],{"quick":"base","idle":"base"})
        self.assertEqual(p95(list(range(1,21))),19)

    def test_disallow_incomplete_runs(self):
        for bad in (self.rows[:-1], self.rows+self.rows[:1], [],self.rows[:1]):
            with self.assertRaises(ValueError):
                cases(dict(cases=bad))

    def test_disallow_bad_identifiers(self):
        for key,bad in ((0,"quick:foot2"),(0,"..:burst3"),(1,"a"),(1,"../a"),(2,""),
                        (3,"1"*64),(3,"gg"),(3,"base")):
            records=[list(x) for x in self.rows]
            records[1][key]=bad
            with self.assertRaises(ValueError):
                cases(dict(cases=records))


if __name__=="__main__":
    unittest.main()
