import unittest

from duel_air_review import review, summary
from test_duel_defense_review import sample


def strike(step, clip, result="Hit", space="Air", window=0, action="Quick", lost=8):
    return dict(step=step, attacker="Player", action=action, space=space, result=result,
                window=window, clip=clip, lost=lost if result == "Hit" else 0)


def start(step, clip, segment):
    return dict(step=step, clip=clip, segment=segment, form="Fist")


class AirEvidence(unittest.TestCase):
    def setUp(self):
        self.r = sample()
        self.r["launches"][0].update(traded=False, followable=True)
        self.r.update(step=330, playerStarts=[start(110, "V", 1)],
                      droppedInput=0, droppedPlayerStarts=0, input=[])

    def tap(self, at=136, action="Quick", phase="Consumed"):
        self.r["input"].append(dict(step=at, action=action, phase=phase))

    def chain(self):
        self.tap()
        self.r["playerStarts"].append(start(140, "Link", 2))
        self.r["strikes"].append(strike(153, "Link"))

    def receipt(self):
        self.chain()
        self.r["launches"][0].update(
            airAudited=True, airStart=140, firstClip="Link", airStrikes=1, airHits=1,
            firstContact=153, firstResult="Hit", dive=0, landing=0, landingResult="",
            damageAfterLift=8, nearestStep=119, nearestAxis="Contact", clearance=0.0)
        return self.r["launches"][0]

    def test_counters_match_replay(self):
        self.receipt()
        self.assertEqual(summary(review(self.r))["connected"], 1)

    def test_wrong_contact_pose_is_not_a_hit(self):
        self.receipt()["clearance"] = .14
        self.assertRaisesRegex(ValueError, "intersection", review, self.r)

    def test_a_later_frame_is_not_opening_evidence(self):
        self.receipt()["nearestStep"] = 120
        self.assertRaisesRegex(ValueError, "outside", review, self.r)

    def test_extra_hit_is_not_a_second_attempt(self):
        self.receipt()["airHits"] = 2
        self.assertRaisesRegex(ValueError, "airHits", review, self.r)

    def test_dive_must_come_from_this_route(self):
        self.receipt()["dive"] = 189
        self.assertRaisesRegex(ValueError, "dive", review, self.r)

    def dive(self):
        self.r["playerStarts"].append(start(186, "DiveLanding", 1))
        self.r["strikes"].append(strike(188, "DiveLanding", action="AirDive", space="Ground"))

    def test_a_chance_is_not_an_action(self):
        row, = review(self.r)
        self.assertEqual(row["outcome"], "no_followup")
        self.assertEqual((1, 0, 0), tuple(summary([row])[k] for k in ("opportunities","started","connected")))

    def test_cancelled_key_is_not_a_move(self):
        self.tap(117, phase="Buffered")
        self.tap(128, phase="Canceled")
        row, = review(self.r)
        self.assertEqual((117, 0, "tap_only", "Canceled"),
                         (row["inputAt"], row["airStart"], row["outcome"], row["killedBy"]))

    def test_a_miss_is_an_attempt(self):
        self.chain()
        self.r["strikes"][-1] = strike(153, "Link", "Miss")
        row, = review(self.r)
        self.assertEqual((1, 0, "Miss", 420),
                         (row["airStrikes"], row["airHits"], row["firstResult"], row["startMs"]))

    def test_extra_damage_window_is_not_second_move(self):
        self.chain()
        self.r["strikes"].append(strike(156, "Link", window=1))
        self.tap(160, "AirDive")
        self.dive()
        row, = review(self.r)
        self.assertEqual((1, 1, 24, 188, "Hit"),
                         (row["airStrikes"], row["airHits"], row["damageAfterLift"], row["landing"], row["landingResult"]))

    def test_dive_has_own_identity(self):
        self.tap(140, "AirDive")
        self.dive()
        row, = review(self.r)
        self.assertEqual(("direct_dive", 0, 140, "Hit"),
                         (row["outcome"], row["airHits"], row["dive"], row["landingResult"]))

    def test_another_jump_cannot_complete_previous_launch(self):
        self.tap(137, "Jump")
        self.chain()
        self.assertEqual(summary(review(self.r))["started"], 0)

    def test_another_combo_cannot_complete_previous_launch(self):
        self.r["playerStarts"].append(start(130, "Quick", 1))
        self.chain()
        self.assertEqual(summary(review(self.r))["connected"], 0)

    def test_only_contacts_before_an_interruption_count(self):
        self.chain()
        self.r["strikes"].insert(1, dict(strike(147, "Other"), attacker="Demon"))
        row, = review(self.r)
        self.assertEqual(("unresolved", 0, 1), (row["firstResult"], row["airHits"], row["airStrikes"]))

    def test_landing_requires_dive(self):
        self.dive()
        self.assertRaises(ValueError, review, self.r)

    def test_broken_chain_is_not_evidence(self):
        self.r["playerStarts"].append(start(140, "Third", 3))
        self.assertRaises(ValueError, review, self.r)

    def test_incomplete_player_history_is_not_evidence(self):
        self.r["droppedPlayerStarts"] = 1
        self.assertRaises(ValueError, review, self.r)

    def test_ground_contact_is_not_air_contact(self):
        self.chain()
        self.r["strikes"][-1]["space"] = "Ground"
        self.assertRaises(ValueError, review, self.r)


if __name__ == "__main__":
    unittest.main()

