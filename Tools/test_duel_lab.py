import unittest

from duel_lab import GRID, f1, freeze, score


def round_log(delay=50):
    events = []
    for i, response in enumerate(("Retreat", "Guard")):
        start = 10 + i * delay
        events.append(dict(startStep=start, endStep=start + 10, responseStep=start + 5,
                           response=response, distance="Mid", opener="Quick", clip=str(i),
                           startPlayerPhase="Ready", windupSeconds=.25, status="Eligible"))
    return dict(fixedStepSeconds=.02, opportunities=events)


class LabTests(unittest.TestCase):
    def test_fewer_samples_can_add_false_alarms(self):
        log = round_log()
        self.assertEqual(score(log, (1, 24))["fp"], 1)
        self.assertEqual(score(log, (2, 24))["fp"], 0)
        self.assertEqual(score(round_log(500), (1, 4))["fp"], 0)

    def test_unfinished_event_is_not_evidence(self):
        log = round_log(8)
        self.assertEqual(score(log, (1, 24))["fp"], 0)

    def test_guard_gate_uses_only_completed_recent_evidence(self):
        log = round_log()
        # A guard on the forecasted exchange itself must not influence its own prediction.
        self.assertEqual(score(log, (1, 24), guard_seconds=24)["fp"], 1)
        for e in log["opportunities"]:
            for k in ("startStep", "endStep", "responseStep"):
                e[k] += 100
        guard = dict(log["opportunities"][1], startStep=10, endStep=30, responseStep=15, clip="guard")
        log["opportunities"].insert(0, guard)
        self.assertEqual(score(log, (1, 24), guard_seconds=24)["fp"], 0)
        self.assertEqual(score(log, (1, 24), guard_seconds=1)["fp"], 1)
        guard["status"] = "BusyAtTell"
        self.assertEqual(score(log, (1, 24), guard_seconds=24)["fp"], 1)

    def test_screening_cannot_read_unseen_rounds(self):
        only = [({"group": "sweep"}, round_log())]
        locked = freeze(only)
        self.assertEqual(len(locked["training"]), 18)
        self.assertIn(tuple(locked["selected"]), GRID)
        self.assertEqual(locked, freeze(only + [({"group": "unseen"}, None)]))
        with self.assertRaises(ValueError):
            freeze([({"group": "audit"}, round_log())])

    def test_each_round_starts_with_no_memory(self):
        logs = [round_log(), round_log()]
        for log in logs:
            log["opportunities"].pop()
        summary = freeze([({"group": "sweep"}, log) for log in logs])
        self.assertTrue(all(x["fn"] == 2 and x["tp"] == 0 for x in summary["training"]))
        self.assertEqual(f1(dict(tp=0, fp=0, fn=0)), 0)
