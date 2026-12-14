import unittest

from duel_alternation import decisions


def sample(step, response="Wait", phase="Ready", status="Eligible", window=.3):
    return {"startStep": step, "endStep": step + 15, "response": response,
            "responseStep": step + 7, "startPlayerPhase": phase, "status": status,
            "windupSeconds": window}


def trace(events):
    return list(decisions({"fixedStepSeconds": .02, "opportunities": events}))


class AlternationTests(unittest.TestCase):
    def setUp(self):
        self.past = [sample(10, "Retreat"), sample(40, "Guard"), sample(70, "Retreat")]

    def test_visible_clock_includes_unavailable_tells_without_labels(self):
        results = trace(self.past + [sample(100, "Guard", status="BusyAtTell"), sample(130)])
        self.assertEqual(results[-1]["forecast"], "Retreat")
        self.assertEqual(results[-1]["evidence"], [10, 40, 70])

    def test_reverse_and_future_independence(self):
        first = [sample(10, "Guard"), sample(40, "Retreat"), sample(70, "Guard")]
        a = trace(first + [sample(100, "Guard")])
        b = trace(first + [sample(100, "Retreat"), sample(130, "Guard")])
        self.assertEqual(a[3]["forecast"], "Retreat")
        self.assertEqual(a[3]["forecast"], b[3]["forecast"])
        self.assertEqual(a[3]["evidence"], b[3]["evidence"])
        self.assertFalse(trace(first + [sample(100, window=.18)])[-1]["forecast"])

    def test_reset_on_conflict_and_expiry(self):
        for conflict in ["Retreat", "Wait", "Attack", "Dodge"]:
            out = trace(self.past + [sample(100, conflict), sample(130)])
            self.assertEqual(out[-2]["forecast"], "Guard")
            self.assertFalse(out[-1]["forecast"])
        self.assertFalse(trace(self.past + [sample(1400)])[-1]["forecast"])
        self.assertFalse(trace([sample(10)])[-1]["forecast"])

    def test_held_guard_does_not_supply_fresh_evidence(self):
        held = sample(40, "Guard", phase="Guard")
        self.assertFalse(trace([self.past[0], held, self.past[2], sample(100)])[-1]["forecast"])

    def test_incomplete_log_rejected(self):
        with self.assertRaises(ValueError):
            list(decisions({"fixedStepSeconds": .02, "droppedOpportunities": 1, "opportunities": self.past}))


if __name__ == "__main__":
    unittest.main()
