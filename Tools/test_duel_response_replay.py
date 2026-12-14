"""Offline decision regressions. These synthetic histories are never training samples."""

import random
import unittest

from duel_response_replay import replay


def exchange(step, response, status="Eligible", clip="probe", distance="Near"):
    return {"opener": "Quick", "clip": clip, "distance": distance,
            "startStep": step, "endStep": step + 10,
            "status": status, "response": response}


def predictions(opportunities):
    record = {"fixedStepSeconds": .02, "opportunities": opportunities}
    return [row["prediction"] for row in replay(record)]


class ResponseRegression(unittest.TestCase):
    def test_early_parry_then_change(self):
        events = [exchange(i * 40, response) for i, response in enumerate(
            ["EarlyParry", "EarlyParry", "Guard", "Guard", "Wait"])]
        rows = predictions(events)
        self.assertEqual([p["state"] for p in rows], ["observe", "observe", "ready", "recheck", "ready"])
        self.assertEqual(rows[2]["response"], "EarlyParry")
        self.assertEqual(rows[4]["response"], "Guard")

    def test_alternating_defenses(self):
        events = [exchange(i * 35, response) for i, response in enumerate(["Guard", "Dodge"] * 8)]
        self.assertTrue(all(p["state"] == "recheck" for p in predictions(events)[2:]))

    def test_random_order_cannot_reveal_future(self):
        rng = random.Random(1214)
        events = [exchange(i * 20, rng.choice(["Guard", "Parry", "Wait", "Retreat"])) for i in range(60)]
        expected = predictions(events)
        for i in range(len(events)):
            changed = events[:i] + [exchange(i * 20, "Attack")]
            self.assertEqual(predictions(changed)[-1], expected[i])
        # Even independent choices can form accidental streaks.
        ready = [i for i, item in enumerate(expected) if item["state"] == "ready"]
        self.assertTrue(ready)
        for i in ready:
            self.assertEqual(events[i - 1]["response"], events[i - 2]["response"])

    def test_ineligible_or_different_context(self):
        events = [exchange(0, "Retreat")]
        for i, reason in enumerate(["BusyAtTell", "OutsideReach", "NoReactionWindow", "Interrupted"], 1):
            events.append(exchange(i * 30, "Retreat", reason))
        events.extend([exchange(150, "Retreat", clip="other"),
                       exchange(180, "Retreat", distance="Mid"), exchange(210, "Guard")])
        rows = predictions(events)
        self.assertEqual([p["samples"] for p in rows], [0, 0, 0, 1])
        self.assertEqual(rows[-1]["state"], "observe")

    def test_history_expiry_and_reset(self):
        events = [exchange(0, "Retreat"), exchange(20, "Retreat")]
        self.assertEqual(predictions(events + [exchange(385, "Wait")])[-1]["state"], "ready")
        self.assertEqual(predictions(events + [exchange(386, "Wait")])[-1]["samples"], 1)
        self.assertEqual(predictions([exchange(0, "Wait")])[0]["samples"], 0)


if __name__ == "__main__":
    unittest.main()
