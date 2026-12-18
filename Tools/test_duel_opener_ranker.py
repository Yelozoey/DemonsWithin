import copy
import unittest

from duel_opener_ranker import FEATURES, PROFILES, fit, score, splits, vector, verify_run
from duel_payoff import PREFIX


class OpenerRankerTests(unittest.TestCase):
    def test_no_future_or_script_inputs(self):
        row = dict(before=dict(player=dict(position=dict(x=1, z=0), health=20),
                               demon=dict(position=dict(x=2, z=0), health=40)),
                   evidence=[1, 4, 8], step=12, forecast="Guard", original="Thrust")
        baseline = vector(row)
        row.update(policy="oracle", variant=12, response="Guard", net120=100, selected="Delayed",
                   status="Eligible", counterStarts=12)
        self.assertEqual(baseline, vector(row))
        row["before"]["demon"]["health"] -= 10
        self.assertNotEqual(baseline, vector(row))

    def test_group_splits(self):
        rows = [dict(policy=p, variant=i) for p in PROFILES for i in range(12)]
        seen = []
        for _, _, train, test in splits(rows):
            self.assertTrue(train and test)
            for field in ("policy", "variant"):
                self.assertFalse({r[field] for r in train} & {r[field] for r in test})
            seen.extend(test)
        self.assertCountEqual(rows, seen)

    def test_learns_gain_and_rejects_alias(self):
        row = dict(step=120, original="Quick", x=[1.] + [0.] * (len(FEATURES) - 1),
                   net120=dict(original=6, thrust=10, delayed=5))
        model = fit([row] * 10)
        self.assertEqual(score(model, row), ("thrust", [4., -1.]))
        self.assertEqual(score(model, dict(row, original="Thrust"))[0], "original")
        self.assertEqual(score(model, dict(row, step=0))[0], "original")
        self.assertEqual(score(dict(model, margin=5), row)[0], "original")
        with self.assertRaises(ValueError):
            fit([row] * 7)

    def test_reject_changed_score_or_outcome(self):
        base = dict.fromkeys((*PREFIX, "actual", "selected", "net60", "net120", "ticks", "finalPlayer",
                              "finalDemon", "status", "response", "counterStarts", "counterInputs", "damageTaken"), 0)
        ranked = dict(base, thrustGain=2., delayedGain=1., rankPick="thrust")
        row = dict(pick="thrust", step=1, gains=[2., 1.])
        self.assertEqual(verify_run(dict(thrust=base, ranker=ranked), row), 0.)
        for key in ("net120", "actual", "rankPick", "delayedGain", "before"):
            bad = copy.deepcopy(ranked)
            bad[key] = 999
            with self.assertRaises(ValueError):
                verify_run(dict(thrust=base, ranker=bad), row)
