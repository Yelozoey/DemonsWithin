import unittest

from duel_reply_costs import inspect_round, paired


def cases():
    for mode in ("commit", "confirm", "wait", "guard"):
        link = mode in ("commit", "confirm")
        yield dict(policy=mode, gap="3.2", retreat="-12", delay="3", first="Miss",
                   miss="25", press="28", answer="28", second="30" if link else "0",
                   result="Hit" if link else "None", dealt="12" if link else "0", taken="0" if link else "24")


def sample():
    previous = dict(miss=12, observed=13, previous=0, eligible=False, committed=False)
    current = dict(miss=32, observed=33, previous=12, eligible=True, rechecking=False, streak=2,
                   committed=True, actual="Lucy_Fist05_1_Root", planId=7, parentPlanId=7,
                   start=45, second=66, end=92, firstResult="Miss", secondResult="Hit")
    return dict(droppedMissReplies=0, droppedStrikes=0, step=100, missReplies=[previous, current],
                strikes=[dict(step=60, attacker="Demon", result="Miss"),
                         dict(step=75, attacker="Demon", result="Hit")])


class ReplyCosts(unittest.TestCase):
    def test_paired(self):
        report = paired(cases())
        self.assertEqual(report["pairs"], 1)
        self.assertEqual(report["misses"]["early"]["wait"]["net"], -24)
        self.assertEqual(report["misses"]["early"]["confirm"]["net"], 12)

    def test_invalid_pairs(self):
        items = list(cases())
        for bad in (items[:-1], items + items[:1], [dict(items[0], miss="29")] + items[1:],
                    [items[0], dict(items[1], second="28")] + items[2:]):
            with self.assertRaises(ValueError):
                paired(bad)

    def test_confirmed_hit(self):
        events, starts = inspect_round(sample())
        self.assertEqual(len(events), 2)
        self.assertEqual(starts, [events[32]])

    def test_unlinked_or_incorrect(self):
        for change in (dict(parentPlanId=6), dict(second=0), dict(firstResult="Hit"), dict(miss=12),
                       dict(previous=11), dict(rechecking=True), dict(start=33), dict(eligible=False)):
            data = sample()
            data["missReplies"][1].update(change)
            with self.assertRaises(ValueError):
                inspect_round(data)

    def test_interrupted(self):
        data = sample()
        data["missReplies"][1].update(second=0, secondResult="", parentPlanId=0, status="hit", end=62)
        self.assertEqual(len(inspect_round(data)[1]), 1)

    def test_truncation(self):
        with self.assertRaises(ValueError):
            inspect_round(dict(sample(), droppedMissReplies=1))
