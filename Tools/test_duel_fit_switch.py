"""The fitted direction must only move the newly proposed branch."""
from pathlib import Path
import sys
import unittest

import numpy as np

sys.path.insert(0, str(Path(__file__).parent/"DuelLearning"))
from corpus import COPY, SWITCH
from fit_switch import action_token, branch_weights, eligible
from fit_impacts import project


class ForecastFit(unittest.TestCase):
    def test_token_is_independent(self):
        positive = dict(choices=[COPY, SWITCH], target=SWITCH, kind="observed")
        no = dict(positive, target=COPY)
        self.assertEqual(action_token([(positive,[44,10]),(no,[10,44])]), 44)
        with self.assertRaises(ValueError):
            action_token([(positive,[44,10]),(dict(no,choices=[COPY]),[10,44])])
        with self.assertRaises(ValueError):
            action_token([(positive,[44,10]),(no,[44,10])])

    def test_repeat_does_not_multiply_total_weight(self):
        row = dict(source="trial", facts="本局对手起手10次。", move=31, kind="observed")
        weights = branch_weights([dict(row, move=n) for n in range(31,36)]+[dict(row,source="other")])
        self.assertAlmostEqual(float(weights[:-1] @ weights[:-1]), weights[-1]**2)

    def test_orthogonal_readout(self):
        rng = np.random.default_rng(139)
        weights = rng.normal(size=(17,240))
        self.assertTrue(np.allclose(weights @ project(weights,list(range(17)),[12]), np.eye(17)[:,[12]]))

    def test_do_not_trade_pressure_or_legacy_for_forecast(self):
        old = dict(legacy=9,observed=.6,portrait=.8,reconstructed=.8,style_control=1.,
                   counterfactual=.93,paired=.78,danger=3,due=0,contrasts=0)
        record = dict(old, rms_ratio=.08,max_ratio=.34,contrasts=2,due=3)
        self.assertTrue(eligible(record, old))
        for key in ("legacy","danger","paired","portrait","contrasts","due"):
            self.assertFalse(eligible(dict(record, **{key: 0}), old))
