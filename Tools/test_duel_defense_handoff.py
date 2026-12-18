from pathlib import Path
import sys
import unittest

sys.path.insert(0,str(Path(__file__).parent/"DuelLearning"))
from corpus import AFTER_STEP
from switch_score import verify_defenses


def trace():
    rows=[dict(id=1, used="bait_step", usedAt=10, baitSteps=3, baitReplyStep=14, baitCounterAt=48,
               baitDefenses=1,selection={"reply":AFTER_STEP}),
          dict(id=2,protectedProbe=1,step=14,receivedAt=21,appliedAt=23,usedAt=24,
               player=True,attack=True,used="cover_string",selection={"tactic":"cover_string"},
               actorVersion=7,defenseSeen=24,defenseVersion=7,defenseDelayMs=198,firstImpact=29)]
    log=dict(fixedStepSeconds=.02,opponentBehaviors=[dict(planId=2,source="LLM",move="guard",step=24)],
             llm=[dict(kind=name,step=when,tactic="cover_string",requestId=1,evidence=[2,14,7])
                  for name,when in (("style_cover_pending",23),("style_cover",24))])
    return rows,log


class ProtectedCounter(unittest.TestCase):
    def test_owns_its_own_plan(self):
        r,d=trace()
        verify_defenses(r,d)
        r[0]["baitCounterAt"]=0
        verify_defenses(r,d)

    def test_impossible_guard(self):
        for key,bad in (("protectedProbe",0),("defenseSeen",26),("defenseVersion",8),("defenseDelayMs",150),
                        ("defenseDelayMs",215),("firstImpact",22),("receivedAt",24),("used","leave_string")):
            with self.subTest(key=key):
                r,d=trace()
                r[1][key]=bad
                with self.assertRaises(ValueError):
                    verify_defenses(r,d)

    def test_check_actual_movement_and_order(self):
        for key in ("llm","opponentBehaviors"):
            r,d=trace()
            d[key].pop(0)
            with self.assertRaises(ValueError):
                verify_defenses(r,d)
        r,d=trace()
        r[0]["baitCounterAt"]=24
        with self.assertRaises(ValueError):
            verify_defenses(r,d)


if __name__=="__main__":
    unittest.main()
