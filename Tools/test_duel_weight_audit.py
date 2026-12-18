"""The identity reported in an audit belongs to the engine, never its reply."""
from pathlib import Path
import sys
import unittest

sys.path.insert(0,str(Path(__file__).parent/"DuelLearning"))
from battle import identity_check
from crossover import matched


class AuditIdentityTest(unittest.TestCase):
    def test_actual_and_requested_are_distinct_fields(self):
        item=dict(weights="a"*64, requestedWeights="a"*64, text="反复出手，收招反击")
        self.assertEqual(identity_check([item,item],"a"*64),("a"*64,"a"*64))

    def test_old_record_is_not_mistaken_for_a_request(self):
        self.assertEqual(identity_check([dict(weights="base")]),("base",""))

    def test_four_weight_inputs_share_one_set(self):
        names=["one=two=three=four","five=six=seven=eight"]
        weights=["r9","r10","base","r5"]
        rows=list(matched(names,weights))
        self.assertEqual(rows[3],("four","r5"))
        self.assertEqual(rows[6],("seven","base"))
        for bad in (["one=two=three"],["one=two=three=one"],names*2,["one=two=..=four"]):
            with self.assertRaises(ValueError):
                list(matched(bad,weights))
        with self.assertRaises(ValueError):
            list(matched(names,weights[:3]+["base"]))

    def test_strict_consistency(self):
        good=dict(weights="r10",requestedWeights="r10")
        for wrong in (dict(weights="r10"),dict(weights="base",requestedWeights="r10"),
                      dict(weights="r10",requestedWeights="r9"),{},dict(weights="base")):
            with self.assertRaises(ValueError):
                identity_check([good,wrong])
        with self.assertRaises(ValueError):
            identity_check([good],"r9")
        with self.assertRaises(ValueError):
            identity_check([dict(weights="base",requestedWeights="r10")])


if __name__=="__main__":
    unittest.main()
