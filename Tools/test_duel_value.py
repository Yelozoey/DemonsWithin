import unittest

from duel_value import choose, compare_without_forecast, estimate, failure, verify_choice


def result(i, gain=6):
    return dict(step=50, original="Quick", variant=i, forecast="Guard",
                net120=dict(original=10, thrust=10+gain, delayed=7))


class FrozenValue(unittest.TestCase):
    def test_forecast_comparison_uses_history_and_executed_move(self):
        history = [dict(result(i), forecast="Guard" if i % 2 else "Retreat") for i in range(8)]
        row = dict(result(90, -100), caseId="new",
                   moves=dict(value="Quick", thrust="Thrust", original="Quick"))
        summary = compare_without_forecast(history, [dict(step=0), row])
        self.assertEqual((summary["active"], summary["differing"]), (1, ["new"]))
        row["moves"]["value"] = "Thrust"
        self.assertEqual(compare_without_forecast(history, [row])["differing"], [])

    def test_failure_requires_better_measured_alternative(self):
        row = dict(result(1), caseId="sample", label="correct", evidence=[1, 2, 3],
                   moves={"value": "Quick"})
        row["net120"]["value"] = 10
        self.assertEqual(failure(row, 120, "value")["kind"], "kept")
        row["moves"]["value"] = "Delayed"
        row["net120"]["value"] = 7
        case = failure(row, 120, "value")
        self.assertEqual((case["kind"], case["gap"], case["gain"]), ("loss", 9, -3))
        row["net120"]["value"] = 16
        self.assertIsNone(failure(row, 120, "value"))
        self.assertIsNone(failure({"step": 0, "net120": {}}, 120, "value"))

    def test_reject_mismatched_fifth_run(self):
        model = estimate([result(i) for i in range(8)])
        row = dict(result(50), policy="flip")
        group = {arm: {"step": 50} for arm in ("original", "thrust", "delayed", "prediction")}
        with self.assertRaisesRegex(ValueError, "five arms"):
            verify_choice(model, group, row)
        group["value"] = {"step": 51}
        with self.assertRaisesRegex(ValueError, "execution mismatch"):
            verify_choice(model, group, row)

    def test_independent_openings_required(self):
        records = [result(i) for i in range(7)]
        self.assertEqual(choose(estimate(records * 4), "Quick", "Guard"), "original")
        model = estimate(records + [result(8)])
        self.assertEqual(choose(model, "Quick", "Guard"), "thrust")
        self.assertEqual(choose(model, "Quick", "Retreat"), "original")

    def test_uncertain_gain_and_absent_data_keep_original(self):
        rows = [result(i, -30 if i == 1 else 6) for i in range(8)]
        model = estimate(rows + [{"step": 0}])
        self.assertEqual(model["active"], 8)
        self.assertEqual(choose(model, "Quick", "Guard"), "original")

    def test_seed_weight_and_future_labels(self):
        rows = [result(i) for i in range(8)] + [result(0, 10)] * 3
        model = estimate(rows)
        self.assertEqual(model["rules"][0]["thrust"]["mean"], 6.375)
        for row in rows:
            row.update(response="Wait", policy="random", label="incorrect", counterStarts=5)
        self.assertEqual(estimate(rows), model)
