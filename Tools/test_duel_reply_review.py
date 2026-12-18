import csv
import json
from pathlib import Path
import tempfile
import unittest

from duel_reply_review import trial


class ReplyAuditTests(unittest.TestCase):
    def setUp(self):
        data = tempfile.TemporaryDirectory()
        self.addCleanup(data.cleanup)
        self.folder = Path(data.name)
        self.context = dict(afterMiss=dict(pattern="rush", consecutiveRush=2), goals=[dict(goal="catch_rush")])
        self.attacks = [
            ["test", 50, "Lucy_Fist05_1_Root", "LlmPlan", 1, "double_fist", 0],
            ["test", 71, "Lucy_Fist05_2_Root", "Baseline", 0, "", 1]]
        self.events = [
            dict(kind="request", step=10),
            dict(kind="selected", step=31, goal="catch_rush", branches=["double_fist", "chase_far"]),
            dict(kind="strategy_applied", step=32),
            dict(kind="used", step=50, tactic="double_fist")]

    def review(self):
        self.events[0]["modelContext"] = json.dumps(self.context)
        (self.folder / "test.jsonl").write_text(
            "\n".join(json.dumps(dict(x, requestId=1)) for x in self.events), encoding="utf-8")
        with (self.folder / "starts.csv").open("w", encoding="utf-8", newline="") as output:
            log = csv.writer(output)
            log.writerow("scenario step clip source plan branch parent".split())
            log.writerows(self.attacks)
        return trial(self.folder, "test")[0]

    def test_second_requires_parent(self):
        self.assertTrue(self.review()["second"])
        self.attacks[1][-1] = 0
        self.assertFalse(self.review()["second"])

    def test_selection_alone_is_not_execution(self):
        self.events = self.events[:2]
        self.attacks = []
        self.assertFalse(self.review()["opener"])

    def test_local_action_cannot_be_credited_to_model(self):
        self.attacks[0][3] = "ExpectRush"
        with self.assertRaises(ValueError):
            self.review()

    def test_invalid_read(self):
        self.context["afterMiss"]["pattern"] = "no_early_attack"
        with self.assertRaises(ValueError):
            self.review()

    def test_duplicate_execution(self):
        self.events.append(self.events[-1])
        with self.assertRaises(ValueError):
            self.review()

    def test_third_observation_required(self):
        self.context["afterMiss"]["stepIn"] = True
        with self.assertRaises(ValueError):
            self.review()
