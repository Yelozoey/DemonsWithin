"""Exclude mismatched physical runs from a timing comparison."""
import unittest

from duel_retreat_review import report


class MotionReview(unittest.TestCase):
    def rows(self):
        a = dict(form=0,gap=.95,lead=6,arm="normal",step=7,executed=0,first=-1,
                 travel=0,frames=0,projected=0,verdict="Hit",loss=12,defense="False")
        b = dict(a,arm="forecast",executed=1,first=1,travel=1.8,projected=1.4,frames=12,
                 verdict="Miss",loss=0)
        return a,b

    def test_credit_only_matching_motion(self):
        a,b=self.rows()
        proof=report([a,b],False)
        self.assertEqual(proof["common"],1)
        self.assertEqual(proof["near"]["forecast"]["pureWhiffs"],1)
        proof=report([a,dict(b,defense="True")],False)
        self.assertEqual(proof["near"]["forecast"]["pureWhiffs"],0)
        for excluded in (dict(b,step=8),dict(b,step=-1),dict(b,verdict="None")):
            self.assertEqual(report([a,excluded],False)["common"],0)

    def test_incomplete_and_contradictory(self):
        a,b=self.rows()
        for rows in ([a],[a,b,b],[a,dict(b,projected=0)],[a,dict(b,first=-1)]):
            with self.assertRaises(ValueError):
                report(rows,False)
        with self.assertRaises(ValueError):
            report([a,b])
