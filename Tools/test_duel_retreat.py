"""Counterexamples for the shared retreat forecast. All events here are synthetic."""
import unittest

from duel_response_replay import replay


def event(step, response="Retreat", **extra):
    return dict({"startStep": step, "endStep": step + 13, "startPlayerPhase": "Ready",
                 "clip": str(step), "opener": "Quick", "distance": "Mid", "status": "Eligible",
                 "windupSeconds": .26, "response": response}, **extra)


def forecasts(*events):
    return [row["prediction"] for row in replay(
        {"fixedStepSeconds": .02, "opportunities": events}, strategy="transfer")]


class RetreatTests(unittest.TestCase):
    def test_unseen_clip_has_distinct_evidence(self):
        first, second, third = forecasts(event(1), event(30, opener="Delayed"), event(60))
        self.assertEqual([first["state"], second["state"], third["state"]], ["observe", "tentative", "ready"])
        self.assertEqual(third["evidence"], [1, 30])

    def test_current_labels_and_future_never_change_forecast(self):
        past = [event(1), event(30)]
        before = forecasts(*past, event(60))[2]
        after = forecasts(*past, event(60, "Guard", result="Guarded", responseStep=68,
                                        radialMetres=-1.2, endStep=99), event(65, "Wait"))[2]
        self.assertEqual(before, after)
        self.assertNotEqual(forecasts(event(1), event(30, endStep=80), event(60))[-1]["state"], "ready")

    def test_counterexample_suspends_transfer(self):
        for response in ["Guard", "Wait", "Attack", "Approach", "Strafe", "Dodge", "Parry"]:
            rows = forecasts(event(1), event(30), event(60, response), event(90), event(120))
            self.assertEqual([row["state"] for row in rows[-3:]], ["ready", "observe", "tentative"], response)

    def test_zero_evidence_for_invalid_context(self):
        for changes in [{"windupSeconds": .08}, {"startPlayerPhase": "Guard"}, {"distance": "Near"},
                        {"windupSeconds": None}]:
            self.assertEqual(forecasts(event(1), event(30), event(60, **changes))[-1]["state"], "observe")
        self.assertEqual(forecasts(event(1), event(30, status="BusyAtTell"), event(60))[-1]["state"], "tentative")
        self.assertEqual(forecasts(event(1, windupSeconds=None), event(30, windupSeconds=None),
                                   event(60))[-1]["state"], "observe")

    def test_short_wait_is_not_positive_evidence(self):
        rows = forecasts(event(1), event(30, "Wait", windupSeconds=.09), event(60), event(90))
        self.assertEqual(rows[-1]["evidence"], [1, 60])
        self.assertEqual(rows[2]["state"], "tentative")

    def test_fastest_observed_retreat_must_fit_this_window(self):
        history = [event(1, responseStep=13), event(30, responseStep=43)]
        short = forecasts(*history, event(60, windupSeconds=.20))
        long = forecasts(*history, event(60, windupSeconds=.25))
        self.assertEqual(short[-1]["state"], "observe")
        self.assertEqual(long[-1]["state"], "ready")

    def test_second_short_wait_retracts_without_relabeling(self):
        past = [event(1), event(30), event(60, "Wait", windupSeconds=.11, radialMetres=0)]
        second = event(100, "Wait", windupSeconds=.11, radialMetres=0)
        self.assertEqual(forecasts(*past, second, event(130))[-1]["state"], "observe")
        partial = event(80, "Wait", windupSeconds=.06, radialMetres=.03, distance="Near")
        prediction = forecasts(*past, partial, second, event(130))[-1]
        self.assertEqual(prediction["evidence"], [1, 30])

    def test_expiry_and_priority(self):
        self.assertEqual(forecasts(event(1), event(30), event(1244))[-1]["state"], "observe")
        rows = forecasts(event(1, "Guard", clip="A"), event(30, "Retreat", clip="A"),
                         event(60), event(90, clip="A"))
        self.assertEqual(rows[-1]["state"], "recheck")


if __name__ == "__main__":
    unittest.main()
