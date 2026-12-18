"""Keep style-switch samples isolated, feasible and identical except for history."""
from pathlib import Path
import random
import sys
import unittest

sys.path.insert(0, str(Path(__file__).parent/"DuelLearning"))
from corpus import BLOCK, DODGE, LINK, LOW, SWITCH, identity
from switch_data import contrasts, pairs, variants


def row():
    return dict(move=91, source="held", kind="observed", instruction="战术",
                facts="本局对手起手11次。最近3次换流式前，都连续用原流式起手3次。当前流式已连续起手2次。常接同样第二招。答案：",
                choices=[SWITCH, LINK], target=LINK, focus="pair")


class Contrast(unittest.TestCase):
    def test_legality_no_menu_leak_and_holdout(self):
        for step in (1, 2):
            first = list(contrasts([row()], set(), 7, step))
            self.assertEqual(list(pairs(first)), [first])
            self.assertEqual([r["target"] for r in first], [LINK, SWITCH])
            self.assertEqual(first[0]["choices"], first[1]["choices"])
            banned = set(map(identity, first))
            self.assertEqual(len(banned), 2)
            other = list(contrasts([row()], banned, 7, step))
            self.assertFalse(banned.intersection(map(identity, other)))
            self.assertEqual(len(list(pairs(other))), 1)

    def test_invalid_menu_age_twin_and_total(self):
        before, due = variants(row(), random.Random(3))
        for case in ([before], [due, due], [before, dict(due, choices=due["choices"][::-1])],
                     [before, dict(due, target=LINK)], [before, dict(due, facts=due["facts"]+"后记。")]):
            with self.assertRaises(ValueError):
                list(pairs(case))
        for old, new in (("3次换", "2次换"), ("11次", "5次"), ("2次。常", "4次。常")):
            bad = dict(row(), facts=row()["facts"].replace(old, new))
            with self.assertRaises(ValueError):
                variants(bad, random.Random(0))

    def test_pressure_and_unlabelled_are_not_positive_targets(self):
        sample = row()
        sample.update(facts=sample["facts"]+LOW, choices=[SWITCH, LINK, BLOCK, DODGE])
        self.assertFalse(variants(sample, random.Random(0)))
        self.assertFalse(variants(dict(row(), choices=[SWITCH]), random.Random(0)))
        self.assertFalse(variants(dict(row(), kind="portrait"), random.Random(0)))
