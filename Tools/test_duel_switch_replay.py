"""Count provenance, retrospective prompt conversion, and version isolation."""
from pathlib import Path
import random
import sys
import unittest

sys.path.insert(0,str(Path(__file__).parent/"DuelLearning"))
from corpus import SWITCH, COPY, identity
from duel_switch_review import fact,statement,verify_switches
from inventory import classify
from switch_data import pairs,variants
from switch_replay import convert,render


class Provenance(unittest.TestCase):
    def test_relationship_preserves_current_facts_and_priorities(self):
        before="本局对手起手11次。最近改用旋踢连续2次。"+fact(3,3)+"当前流式已连续起手2次。旋踢起手重复2次。答案："
        row=dict(move=12,kind="observed",source="trial",facts=before,choices=[COPY,SWITCH],
                 instruction="对战",target=COPY,focus="opener")
        result=convert(row)
        self.assertEqual(result["kind"],"switch_replay")
        self.assertEqual(result["replay_of"],identity(row))
        self.assertNotIn("最近改用",result["facts"])
        self.assertIn("这轮比之前少1次。",result["facts"])
        with self.assertRaises(ValueError):
            render(result["facts"])
        with self.assertRaises(ValueError):
            render(before.replace("旋踢连续2次","旋踢连续1次"))
        controls=variants(dict(result,kind="observed"),random.Random(2),step=2)
        self.assertEqual([c["target"] for c in controls],[COPY,SWITCH])
        self.assertIn("这轮比之前少2次。",controls[0]["facts"])
        self.assertIn("这轮与之前一样长。",controls[1]["facts"])
        self.assertEqual(list(pairs(controls)),[controls])
        with self.assertRaises(ValueError):
            list(pairs([dict(r,facts=r["facts"].replace("少2次","少1次")) for r in controls]))

    def test_audit_needs_the_right_difference(self):
        # Normalize indices: three completed triples plus one current use.
        starts=[(n+1,n//3)for n in range(10)]
        p=dict(switchExamples=3,switchPeriod=3,statements=[statement(3,3)],
               observation=fact(3,3),comparedSwitchCounts=True)
        r=dict(id=10,step=10,observation=fact(3,3)+"当前流式已连续起手1次。这轮比之前少2次。",
               options=[],selection={},usedAt=0)
        self.assertEqual(verify_switches(p,[r],starts),[])
        for wrong in ("这轮比之前少1次。","这轮与之前一样长。",""):
            self.assertTrue(verify_switches(p,[dict(r,observation=r["observation"].replace("这轮比之前少2次。",wrong))],starts))

    def test_intermediate_is_neither_exported_nor_discarded(self):
        chain={"a":None,"b":"a","c":"b","d":"a","e":"a"}
        self.assertEqual(classify({"a","c"},{"d"},chain),
                         {"a":"editor","b":"parent","c":"editor","d":"active","e":"retired"})
        for wrong in ({"x":None},dict(chain,b="c"),dict(chain,b="missing")):
            with self.assertRaises(ValueError):
                classify({"a","c"},{"d"},wrong)
        with self.assertRaises(ValueError):
            classify({"a","d"},{"d"},chain)
