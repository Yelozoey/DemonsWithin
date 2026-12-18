"""Physical retreat and subsequent attacks must have independent traces."""
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).parent/"DuelLearning"))
from corpus import COPY, SWITCH
from switch_score import outcomes, total


def data():
    report = dict(playerStarts=[dict(step=i*20, form=("Fist","Snap Kick","Spin Kick","Sweep Kick")[i//2%4],
                                    segment=1) for i in range(9)], llm=[])
    r = dict(id=19, step=141, openingNumber=8, options=[dict(reply=SWITCH),dict(reply=COPY)],
             observation="最近3次换流式前，都连续用原流式起手2次。当前流式已连续起手2次。拳势起手重复2次。",
             selection=dict(reply=SWITCH),usedAt=0,appliedAt=150,interruption="",verdict="expired")
    return report,r


def motion(key, when):
    return dict(kind=key,step=when,tactic="bait_step",requestId=19)


class GroundTruth(unittest.TestCase):
    def test_repeated_answers_are_one_prediction_and_no_execution(self):
        d,r = data()
        stats = total(list(outcomes("x",[r,dict(r,id=20)],d)))
        self.assertEqual((stats["expected"],stats["dueWindows"],stats["dueSelected"]),(2,1,2))
        self.assertEqual((stats["actedWindows"],stats["changed"]),(0,1))
        d["playerStarts"].pop()
        stats = total(list(outcomes("x",[r],d)))
        self.assertEqual((stats["unfinished"],stats.get("changed",0)),(1,0))

    def test_only_measure_the_selected_backstep(self):
        d,r=data()
        r.update(usedAt=155,used="bait_step")
        with self.assertRaises(ValueError):
            list(outcomes("x",[r],d))
        d["llm"] = [motion("style_executed",155),
                    dict(motion("bait_outcome",177),evidence=[155,160],reason="Hit",basis="no_defense")]
        result=total(list(outcomes("x",[r],d)))
        self.assertEqual((result["dueActed"],result["Hit:no_defense"]),(1,1))
        d["llm"][1]["evidence"][-1]=170
        with self.assertRaises(ValueError):
            list(outcomes("x",[r],d))

    def test_movement_cannot_restart_or_claim_an_absent_result(self):
        d,r=data()
        d.update(step=225,fixedStepSeconds=.02,llm=[motion("style_executed",155)])
        r.update(usedAt=155,used="bait_step",baitSteps=16,baitLastStep=170,baitMetres=.81)
        result=list(outcomes("x",[r],d))
        self.assertEqual(result[0]["travelCm"],"81.0")
        self.assertEqual(result[0]["outcomes"],"unresolved")
        for changed in (dict(baitSteps=15),dict(baitSteps=31,baitLastStep=185),
                        dict(baitOutcome="Miss"),dict(baitMetres=float("inf")),dict(baitMetres=0)):
            with self.assertRaises(ValueError):
                list(outcomes("x",[dict(r,**changed)],d))

    def test_invalid_or_expired_reference(self):
        d,r=data()
        d["llm"] = [motion("style_executed",161)]
        for bad in (dict(r,openingNumber=9),dict(r,usedAt=161,used="bait_step")):
            with self.assertRaises(ValueError):
                list(outcomes("x",[bad],d))
