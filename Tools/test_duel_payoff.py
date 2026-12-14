import unittest

from duel_payoff import ARMS, attribute, pair_runs, same_frequency, summarize


def fixture():
    runs = []
    for arm, pick, damage in zip(ARMS, ["Quick", "Thrust", "Thrust", "Delayed"], [8, 10, 10, 6]):
        runs.append(dict(arm=arm, policy="flip", variant=48, step=100, tick=104, tell=5,
                         forecast="Retreat", evidence=[10, 40, 70], original="Quick",
                         thrust="Thrust", delayed="Delayed", selected=pick, actual=pick,
                         before={"step": 100, "player": {"health": 100}, "demon": {"health": 100}},
                         status="Eligible", response="Guard" if arm == "original" else "Retreat",
                         ticks=120, net60=damage, net120=damage - 3, damageTaken=3,
                         finalPlayer=100 - damage, finalDemon=97, counterInputs=1, counterStarts=1))
    return runs


class MatchedTrials(unittest.TestCase):
    def test_attribution_separates_prediction_from_gain(self):
        row, = pair_runs(fixture())
        self.assertEqual(attribute(row, 120), "incorrectWin")
        row["label"] = "correct"
        row["net120"]["prediction"] -= 10
        self.assertEqual(attribute(row, 120), "correctLoss")
        self.assertEqual(attribute(row, 60), "correctWin")
        row["changed"] = False
        with self.assertRaises(ValueError):
            attribute(row, 120)
    def test_same_frequency_preserves_script_and_count(self):
        row, = pair_runs(fixture())
        second = dict(row, forecast="Guard", net120=dict(original=5, prediction=4, thrust=2, delayed=4))
        report = same_frequency([row, second, dict(row, policy="random")], 120)
        # Original assignment gives +1, swapped gives -5. The random profile has no possible swap.
        self.assertEqual(report["byPolicy"]["flip"]["expected"], -2)
        self.assertEqual(report["difference"], 3)
        self.assertEqual(report["informative"], 2)

    def test_original_response_is_the_label(self):
        row, = pair_runs(fixture())
        self.assertEqual(row["label"], "incorrect")
        self.assertEqual(summarize([row], 120)["gain"], {"prediction": 2, "thrust": 2, "delayed": -2})

    def test_untriggered_groups_are_in_denominator(self):
        runs = fixture()
        for r in runs:
            r.update(step=0, tick=-1, actual="", selected="", evidence=[], forecast="", ticks=0,
                     net60=0, net120=0, finalPlayer=100, damageTaken=0)
        report = summarize(list(pair_runs(runs)), 120)
        self.assertEqual((report["n"], report["active"], report["tied"]), (1, 0, 1))
        runs[0]["net120"] = -1
        with self.assertRaises(ValueError):
            list(pair_runs(runs))

    def test_reject_corrupt_results(self):
        for field, value in [("step", 101), ("actual", "Delayed"), ("net60", 20), ("finalPlayer", 91)]:
            with self.subTest(field=field), self.assertRaises(ValueError):
                runs = fixture()
                runs[1][field] = value
                list(pair_runs(runs))

    def test_reject_future_and_incomplete(self):
        runs = fixture()
        for r in runs:
            r["evidence"][-1] = r["step"]
        for sample in [runs, fixture()[:-1], fixture() + fixture()]:
            with self.assertRaises(ValueError):
                list(pair_runs(sample))
