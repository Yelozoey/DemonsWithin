import unittest
from duel_read_ranker import features, folds, PROFILES, choices, annotate, expired


class ReadRankerTests(unittest.TestCase):
    def setUp(self):
        self.row = dict(before=dict(player=dict(position=dict(x=1, z=0), health=20),
                                    demon=dict(position=dict(x=2, z=0), health=40)),
                        history=dict(starts=[10, 81], ends=[24, 94], results=["Mikiri", "Hit"]),
                        step=200, forecast="Unknown", original="Quick")
        self.row["x"] = features(self.row)
        self.model = dict(margin=1., thrust=[1.5]+[0.]*14, delayed=[0.]*15)
        self.blind = dict(margin=1., thrust=[1.5]+[0.]*8, delayed=[0.]*9)

    def test_inputs_are_past_only(self):
        x = self.row["x"]
        self.assertEqual(x[9:], [.4, .2, .5, 0, .56, .265])
        self.row.update(response="Retreat", strike="Mikiri", preset="learn", net120=99, next="Thrust")
        self.assertEqual(x, features(self.row))
        for change in (dict(ends=[24, 200]), dict(ends=[24, 201]), dict(ends=[24]), dict(starts=[10, 23]),
                       dict(results=["None", "Hit"])):
            with self.assertRaises(ValueError):
                features(dict(self.row, history=dict(self.row["history"], **change)))

    def test_recent_rule_and_fallback(self):
        pick, _ = choices(self.row, self.model, self.blind, {})
        self.assertEqual((pick["legacy"], pick["rule"], pick["keep"]), ("original", "delayed", "original"))
        self.row["step"] = 425
        self.row["x"] = features(self.row)
        self.assertEqual(choices(self.row, self.model, self.blind, {})[0]["rule"], "thrust")
        self.assertEqual(set(choices(dict(step=0), {}, {}, {})[0].values()), {"original"})

    def test_unity_mismatch(self):
        self.row.update(runtime="thrust", runtimeGains=[1.5, 0])
        annotate([self.row], self.model, self.blind, {})
        for change in (dict(runtime="original"), dict(runtimeGains=[2, 0])):
            with self.assertRaises(ValueError):
                annotate([dict(self.row, **change)], self.model, self.blind, {})

    def test_expire_only_after_400_steps_since_last_counter(self):
        self.assertFalse(expired(dict(self.row, step=424)))
        self.assertTrue(expired(dict(self.row, step=425)))
        self.row["history"]["results"] = ["Mikiri", "Mikiri"]
        self.assertFalse(expired(dict(self.row, step=425)))
        self.row["history"]["results"] = ["Hit", "Hit"]
        self.assertFalse(expired(dict(self.row, step=999)))

    def test_paired_scripts_stay_in_same_split(self):
        rows = [dict(policy=p, variant=v, preset=s) for s in ("ignore", "read") for p in PROFILES for v in range(8)]
        tested = []
        for train, test in folds(rows):
            for k in ("policy", "variant"):
                self.assertTrue({r[k] for r in train}.isdisjoint({r[k] for r in test}))
            tested.extend(test)
        self.assertCountEqual(rows, tested)
