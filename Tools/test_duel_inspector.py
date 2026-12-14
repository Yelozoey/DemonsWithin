import unittest

from duel_inspector import build, prepare


class InspectorTests(unittest.TestCase):
    def test_legacy_events_and_html_escaping(self):
        sample = prepare({"step": 25, "opportunities": [], "clientId": "private"}, "</script><div>")
        self.assertNotIn("clientId", sample["record"])
        self.assertEqual(sample["frames"], [])
        html = build([sample])
        self.assertNotIn("</script><div>", html)
        self.assertNotIn("/*DATA*/[]", html)

    def test_retained_range(self):
        frame = dict(step=3, time=.06, nodes=["Strike"], states=["Success"], active=0)
        src = dict(version=1, record=dict(step=3, opportunities=[]), frames=[frame], dropped=2)
        self.assertEqual(prepare(src, "trace")["dropped"], 2)
        for key, value in (("step", 2), ("states", []), ("active", 1)):
            with self.subTest(field=key), self.assertRaises(ValueError):
                prepare(dict(src, frames=[{**frame, key: value}]), "trace")
        with self.assertRaises(ValueError):
            prepare(dict(src, dropped=0), "trace")
