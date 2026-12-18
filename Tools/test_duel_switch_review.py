"""Verify switch forecasts strictly against the prefix of real attack starts."""
from pathlib import Path
import sys
import unittest

sys.path.insert(0,str(Path(__file__).parent/"DuelLearning"))
from corpus import SWITCH, LINK, BLOCK, DODGE, LOW, label, portrait
from duel_switch_review import cadence, fact, statement, verify_switches


class SwitchRead(unittest.TestCase):
    def test_only_completed_runs_and_overruns(self):
        self.assertEqual(cadence([]),(0,0))
        for n in (1,2,3,4,5):
            before=[k for k in range(3) for _ in range(n)]
            self.assertEqual(cadence(before),(0,0))
            for age in range(1,n+1):
                self.assertEqual(cadence(before+[3]*age),(3,n))
            self.assertEqual(cadence(before+[3]*(n+1)),(0,0))
            self.assertEqual(cadence(before+[3]*(n+1)+[0]),(0,0))

    def test_earlier_choices_cannot_cite_later_opener(self):
        actions=[(100*k+1,k//3%4) for k in range(13)]
        p=dict(switchExamples=4,switchPeriod=3,observation=fact(4,3),
               statements=[statement(4,3),"你偏爱旋踢。"],openers=13)
        row=dict(id=1,step=1101,observation=fact(3,3)+"当前流式已连续起手3次。",
                 options=[dict(reply=SWITCH,evidence=statement(3,3),tactic="bait_step")],
                 selection=dict(reply=SWITCH),usedAt=1145)
        self.assertFalse(verify_switches(p,[row],actions))
        for wrong in (dict(row,step=1001),dict(row,usedAt=1220),
                      dict(row,observation=fact(4,3)+"当前流式已连续起手3次。")):
            self.assertTrue(verify_switches(p,[wrong],actions))
        self.assertTrue(verify_switches(dict(p,switchPeriod=4),[],actions))
        self.assertEqual(portrait(p),("portrait",statement(4,3)))

    def test_same_choices_before_and_at_the_count(self):
        target=[SWITCH,LINK]
        facts=lambda n:fact(4,3)+f"当前流式已连续起手{n}次。常接同样第二招。"
        self.assertEqual(label(facts(1),target)[1],LINK)
        self.assertEqual(label(facts(2),target)[1],LINK)
        self.assertEqual(label(facts(3),target)[1],SWITCH)
        self.assertEqual(label(facts(4),target)[1],LINK)
        self.assertEqual(label(facts(3)+LOW,target+[BLOCK,DODGE])[1],BLOCK)


if __name__=="__main__":
    unittest.main()
