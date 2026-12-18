"""Checks for the paired, two-exchange retreat experiment."""
import unittest
from duel_withdrawal_review import compare


def sample():
    r=dict(gap=".82",lead=7,plan="pull",memory=0,episode=1,start=0,open=1,broken=18,contact=86,
           departed=100,offer=103,taken=108,withheld=0,result="Miss",damage=0,learned=127,dealt=0,received=37)
    p=dict(r,episode=2,start=254,open=255,broken=272,contact=340,departed=354,offer=357,taken=368,learned=382)
    return [r,dict(r,memory=1),p,dict(p,memory=1,offer=0,taken=0,withheld=361,result="None",learned=127)]


class WithdrawalReview(unittest.TestCase):
    def test_first_physical_attempt_not_double_counted(self):
        result=compare(sample(),False)
        self.assertEqual(result["all"]["control"]["strikes"],{"Miss":1})
        self.assertEqual(result["all"]["learned"]["started"],0)
        self.assertEqual(result["all"]["learned"]["corrected"],1)

    def test_retreat_and_stop_may_still_be_answered(self):
        rows=[dict(r,plan="pause") for r in sample()]
        rows[-1].update(offer=365,taken=370,result="Hit",damage=12,dealt=25)
        result=compare(rows,False)
        self.assertEqual(result["pause"]["learned"]["dealt"],25)

    def test_missing_or_duplicate_arm(self):
        rows=sample()
        for group in (rows[:-1],[],rows+rows[:1]):
            with self.assertRaises(ValueError):
                compare(group,False)
        with self.assertRaises(ValueError):
            compare(rows)

    def test_cannot_learn_from_non_miss(self):
        for key,value in (("result","Hit"),("taken",0),("damage",2),("departed",111),("learned",0)):
            group=sample()
            for r in group[:2]:
                r[key]=value
            with self.assertRaises(ValueError):
                compare(group,False)

    def test_missing_handoff_or_wrong_event(self):
        for i,field,value in ((1,"damage",1),(1,"received",4),(3,"withheld",351),(3,"learned",121),
                              (3,"departed",0),(2,"broken",280),(2,"learned",127),(3,"result","Hit")):
            group=sample()
            group[i][field]=value
            with self.assertRaises(ValueError):
                compare(group,False)
        for plan in ("expired","stay","change"):
            with self.assertRaises(ValueError):
                compare([dict(r,plan=plan) for r in sample()],False)


if __name__=="__main__":
    unittest.main()
