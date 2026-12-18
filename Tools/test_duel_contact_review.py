import unittest

from duel_contact_review import review, summary


def strike(**changes):
    pose = dict(requested=True, seen=True, held=True, targetFrame=14, actualFrame=14.125, gapMetres=.065)
    pose.update(changes)
    return dict(step=94, window=0, attacker="Player", result="Hit", clip="strike",
                space="Ground", lost=12, pose=pose)


class ContactTests(unittest.TestCase):
    def test_contact_choice_retains_both_clocks(self):
        row, = review(dict(strikes=[strike(probes=3, activeFrom=13, activeTo=20, chosenFrame=16.5,
                                          actualFrame=16.5, gapBefore=.52)]))
        self.assertEqual((row["absErrorFrames"], row["selectionError"], row["gapBeforeCm"]), (2.5, 0, 52))

    def test_reject_unconfirmed_arc(self):
        for change in (dict(held=False), dict(probes=5), dict(activeFrom=15),
                       dict(activeTo=16.5), dict(actualFrame=14)):
            fields = dict(probes=3, activeFrom=13, activeTo=20, chosenFrame=16.5, actualFrame=16.5, gapBefore=.52)
            fields.update(change)
            self.assertRaises(ValueError, review, dict(strikes=[strike(**fields)]))

    def test_dropped_exchanges_are_not_a_complete_round(self):
        with self.assertRaises(ValueError):
            review(dict(strikes=[strike()], droppedStrikes=1))

    def test_missing_samples_and_legacy_rounds(self):
        old = strike()
        del old["pose"]
        rows = review(dict(strikes=[old, dict(strike(), pose={}), strike(seen=False, held=False)]))
        self.assertEqual([row["sample"] for row in rows], ["legacy", "excluded", "unseen"])
        self.assertNotIn("gapCm", rows[2])
        self.assertEqual(summary(rows), "3 hits, 1 requested, 0 seen, 0 held")

    def test_hits_only_and_each_side_of_trade(self):
        rows = review(dict(strikes=[strike(), dict(strike(), attacker="Demon"), dict(strike(), result="Guarded")]))
        self.assertEqual([(r["who"], r["step"]) for r in rows], [("Player", 94), ("Demon", 94)])

    def test_do_not_merge_two_windows(self):
        rows = review(dict(strikes=[strike(), dict(strike(), step=101, window=1, lost=0)]))
        self.assertEqual(rows[1]["window"], 1)
        self.assertEqual(rows[1]["lost"], 0)
        self.assertEqual(rows[1]["gapCm"], 6.5)
        self.assertEqual(rows[0]["absErrorFrames"], .125)

    def test_unpaused_samples_separate_and_intersections_do_not_cancel_gaps(self):
        rows = review(dict(strikes=[strike(gapMetres=-.1), strike(gapMetres=.25),
                                   strike(held=False, gapMetres=.91), strike(seen=False)]))
        self.assertEqual(rows[0]["gapCm"], -10)
        line = summary(rows)
        self.assertIn("4 requested, 3 seen, 2 held", line)
        self.assertIn("gap 12.5cm, >24cm 1/2", line)

    def test_reject_bad_samples(self):
        for bad in (dict(requested=False), dict(held="False"), dict(gapMetres=float("nan")),
                    dict(targetFrame=-1), dict(actualFrame=False), dict(actualFrame=float("inf"))):
            with self.subTest(**bad):
                with self.assertRaises(ValueError):
                    review(dict(strikes=[strike(**bad)]))


if __name__ == "__main__":
    unittest.main()
