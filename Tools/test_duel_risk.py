"""Decisions under pressure should depend on the record and the available escape."""
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).parent/"DuelLearning"))
from corpus import BLOCK, DODGE, DOUBLE, COUNTER, COPY, EXPOSED, LOW, SWITCH, AFTER_STEP, PERIOD
from impact_data import status, PATTERN
from risk_data import groups, histories, options
from switch_score import score


def history():
    return dict(kind="observed", source="test", step=81, move=9, instruction="选择",
                choices=[BLOCK,DODGE,COPY,COUNTER], target=BLOCK, focus="cover",
                facts="对手扫踢第1段。本局对手起手6次。地面命中可接3次，实接2次。扫踢起手重复4次。"
                      + DOUBLE + EXPOSED[1] + status(55,0) + "答案：")


class RiskTests(unittest.TestCase):
    def test_constructed_streak_is_consistent(self):
        for older, latest in ((False,4),(True,5)):
            source = history()
            modified = histories(source,older)
            self.assertEqual(PERIOD.search(modified["facts"]).groups(),("3",str(latest),"4"))
            self.assertIn(f"本局对手起手{latest*3+5}次。",modified["facts"])
            self.assertIn(AFTER_STEP,modified["choices"])
            self.assertNotIn(SWITCH,source["choices"])
            self.assertIsNone(histories(modified,False))
        self.assertIsNone(histories(dict(history(),kind="counterfactual"),True))
        self.assertIsNone(histories(dict(history(),facts=history()["facts"].replace("4次","2次")),True))

    def test_known_double_changes_priority(self):
        for older, other in ((False,AFTER_STEP),(True,COPY)):
            row = histories(history(),older)
            for seed in range(5):
                cols = options(row,seed)
                self.assertEqual(cols,options(row,seed))
                block, = groups(reversed(cols))
                self.assertEqual([r["target"] for r in block],[BLOCK,other,DODGE,BLOCK])
                self.assertIn("闪避冷却还剩",block[3]["facts"])
                self.assertTrue(all(r["choices"] == row["choices"] for r in block))

    def test_normal_pressure_with_same_menu(self):
        row=histories(history(),False)
        row["facts"]=PATTERN.sub(status(51,0)+LOW,row["facts"])
        rows=options(row,14)
        group,=groups(rows)
        self.assertEqual([r["target"] for r in group],[BLOCK,DODGE,DODGE,BLOCK])
        self.assertFalse(options(history(),14))
        self.assertFalse(options(dict(row,facts=row["facts"][:-1]),14))

    def test_invalid_control_is_rejected(self):
        rows=options(histories(history(),True),49)
        for changed in (dict(target=DODGE),dict(choices=rows[0]["choices"][:-1]),
                        dict(instruction="changed"),dict(move=7),dict(control=2),
                        dict(facts=rows[2]["facts"])):
            with self.assertRaises(ValueError):
                list(groups([dict(rows[0],**changed)]+rows[1:]))
        with self.assertRaises(ValueError):
            list(groups(rows[:-1]))

    def test_no_free_group_with_three_correct(self):
        rows=options(histories(history(),False),49)
        for i,row in enumerate(rows):
            row.update(base=row["target"] if i else DODGE, candidate=row["target"],
                       id=i+1,before=82.,after=85.)
        result=score(rows,True)
        self.assertEqual(result["base"]["correct_groups"],0)
        self.assertEqual(result["candidate"]["by_history"],[1]*4)

    def test_do_not_relax_other_tasks(self):
        from fit_risk import keep
        baseline=dict.fromkeys(("observed","reconstructed","style_control","counterfactual","switch_control",
                               "switch_replay","copy_control","return_control","portrait","paired","double",
                               "ordinary"),1)
        baseline.update(quads=2,by_condition=[2,2,2,2],rms_ratio=.17,max_ratio=.4)
        good=dict(baseline,quads=3,by_condition=[3,3,3,3])
        self.assertTrue(keep(good,baseline))
        for change in (dict(portrait=0),dict(ordinary=0),dict(max_ratio=.551),dict(rms_ratio=.19),
                       dict(quads=2),dict(by_condition=[3,3,1,3])):
            self.assertFalse(keep(dict(good,**change),baseline))


if __name__=="__main__":
    unittest.main()
