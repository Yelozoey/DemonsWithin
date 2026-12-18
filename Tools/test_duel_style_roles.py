import unittest

from duel_style_roles import grid, replies


class StyleRoleTest(unittest.TestCase):
    def setUp(self):
        before = "Unknown Unknown Rush Rush Unknown Wait Wait Unknown Rush Rush".split()
        delays = (1, 8, 1, 9, 10, 12, 1, 2, 2)
        self.rows = []
        for i, t in enumerate(delays):
            double = before[i] == "Rush"
            lose = double and t <= 8
            self.rows.append(dict(delay=t, prior=before[i], after=before[i + 1],
                                  double=str(double), damage=0 if lose else 24, taken=12 if lose else 0))

    def test_eighth_and_ninth_steps(self):
        self.assertEqual(replies(self.rows)[2:5], ["Rush", "Rush", "Unknown"])

    def test_anticipation_cannot_change_after_bait(self):
        self.rows[3]["double"] = "False"
        with self.assertRaisesRegex(ValueError, "leaked"):
            replies(self.rows)

    def test_real_contact_required(self):
        self.rows[2]["taken"] = 0
        with self.assertRaisesRegex(ValueError, "contact"):
            replies(self.rows)

    def test_matching_cases(self):
        with self.assertRaisesRegex(ValueError, "duplicate"):
            grid([{"seed": "3"}, {"seed": "3"}], "seed", [("3",), ("4",)])
