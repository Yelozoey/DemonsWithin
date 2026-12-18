import unittest

from duel_personality_review import check_moves, check_pairs


class PersonalityAuditTests(unittest.TestCase):
    def setUp(self):
        self.moves = [
            dict(step=10, actor="player", style="snap", segment=1),
            dict(step=31, actor="player", style="snap", segment=1),
            dict(step=48, actor="demon", style="snap", segment=1, source="Imitation", example=31)]
        self.score = dict(arm="ah", script="snap", openers=2, replies=1, copied=1)
        self.data = dict(mirror=dict(playerOpeners=2, demonOpeners=1), personalityEvents=[
            dict(step=48, evidenceStep=31, kind="copy", value="snap", samples=2)])

    def check(self):
        check_moves("snap", self.moves, self.score, self.data)

    def test_observation_before_actual_start(self):
        self.check()

    def test_same_step_cannot_teach(self):
        self.moves[-1]["step"] = 31
        with self.assertRaisesRegex(ValueError, "unsupported copy"):
            self.check()

    def test_different_style_does_not_count(self):
        self.moves[-1]["style"] = "spin"
        with self.assertRaisesRegex(ValueError, "unsupported copy"):
            self.check()

    def test_candidate_is_not_an_attack(self):
        self.data["personalityEvents"].clear()
        with self.assertRaisesRegex(ValueError, "audit mismatch"):
            self.check()

    def test_single_example_insufficient(self):
        self.data["personalityEvents"][0]["samples"] = 1
        with self.assertRaisesRegex(ValueError, "stale evidence"):
            self.check()

    def test_incomplete_timing_matrix(self):
        with self.assertRaisesRegex(ValueError, "missing timing pair"):
            check_pairs([])
