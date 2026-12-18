import unittest

from duel_combat_review import pick, punish_windows


class ReplyTest(unittest.TestCase):
    def test_reject_duplicate_or_different_reply(self):
        rows = [dict(style=s, delay=t, reply="Fist", missStep=10, replyStep=21+t,
                     taken=0, result="Hit") for s in range(4) for t in range(1, 76)]
        self.assertEqual(punish_windows(rows, "Fist")["Sweep"]["Hit"], list(range(1, 76)))
        with self.assertRaises(ValueError):
            punish_windows(rows[:-1] + rows[:1], "Fist")
        rows[0]["reply"] = "Quick"
        with self.assertRaises(ValueError):
            punish_windows(rows, "Fist")


class OpportunityTest(unittest.TestCase):
    def setUp(self):
        self.row = dict(arm="probe", step=500, original="Quick", thrust="Thrust",
                        before={"demon": {"health": 61}},
                        history={"ends": [80], "results": ["Mikiri"]})
        self.prior = [dict(step=t, probed=False) for t in (50, 100, 160, 200)]
        self.full = ("delayed", [0., 12.])
        self.masked = ("thrust", [3., 0.])

    def choose(self, count=3):
        return pick(self.row, self.prior[:count], self.full, self.masked)

    def test_probe_needs_two_later_choices_and_disagreement(self):
        self.assertEqual(self.choose(2), ("delayed", [1., 8.], 1, False))
        self.assertEqual(self.choose(), ("thrust", [2., 4.], 2, True))
        self.assertEqual(self.choose(4), ("thrust", [3., 0.], 3, False))
        self.row["arm"] = "opportunity"
        self.assertEqual(self.choose(), ("delayed", [2., 4.], 2, False))

    def test_skip_costly_or_redundant_probes(self):
        self.row["before"]["demon"]["health"] = 60
        self.assertFalse(self.choose()[-1])
        self.row["before"]["demon"]["health"] = 61
        self.row["original"] = "Thrust"
        self.assertFalse(self.choose()[-1])
        self.row["original"] = "Quick"
        self.prior[2]["probed"] = True
        self.assertFalse(self.choose()[-1])
        self.prior[2]["probed"] = False
        self.row["history"] = dict(ends=[80, 110], results=["Mikiri", "Hit"])
        self.assertFalse(self.choose()[-1])

    def test_reset_after_new_counter(self):
        self.row["history"] = dict(ends=[80, 165], results=["Mikiri", "Mikiri"])
        self.assertEqual(self.choose(), ("delayed", [0., 12.], 0, False))
        self.row["history"] = dict(ends=[80], results=["Hit"])
        self.assertEqual(self.choose(), ("delayed", [0., 12.], 0, False))

    def test_clock_comparison_strict_expiry(self):
        self.row.update(arm="expiry", step=480)
        self.assertEqual(self.choose()[0], "delayed")
        self.row["step"] += 1
        self.assertEqual(self.choose()[0], "thrust")
