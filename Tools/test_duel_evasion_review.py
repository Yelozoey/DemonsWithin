"""Check the link between actual motor actions and measured evasion outcomes."""
import unittest

from duel_evasion_review import check_forecasts, live_row


def trace(length=40):
    return [dict(step=str(i), dodgeVersion="0", pStrike="None", recognized="False", seenFrom="0",
                 perfect="False", defenseSource="", localAttack="") for i in range(1, length + 1)]


def dodge(frames, at=11, version=42):
    frame = frames[at-1]
    frame.update(dodgeVersion=str(version), defenseSource="recognized", seenFrom="2", recognized="True")
    return dict(step=at, actorVersion=version, action="闪避", player=False, attack=False)


def strike(at, player=False):
    return dict(step=at, player=player, attack=True, originPlan=0, damage=12, strike="Hit",
                action="拳势第1段", asset="fist", firstImpact=at+11, firstResult="Hit")


class TestEvasionReview(unittest.TestCase):
    def test_caught_on_start_counts_as_attempt(self):
        frames = trace()
        event = dodge(frames)
        frames[10].update(pStrike="Hit", phase="Stagger")
        out = live_row([event], len(frames), frames)
        self.assertEqual((out["attempts"], out["dodges"]), (1, 0))

    def test_miss_slide_and_player_dodge_do_not_count(self):
        frames = trace()
        event = dodge(frames)
        frames[10]["pStrike"] = "Miss"
        rows = [dict(event, step=2, player=True), dict(event, step=5, action="滑步"), event]
        out = live_row(rows, len(frames), frames)
        self.assertEqual((out["attempts"], out["dodges"]), (1, 0))

    def test_tail_counted_once_and_at_boundary(self):
        frames = trace()
        event = dodge(frames)
        for t in range(11, 15):
            frames[t-1].update(dodgeVersion="42", pStrike="Dodged")
        frames[30]["pStrike"] = "Hit"  # +400 ms inclusive
        out = live_row([event], len(frames), frames)
        self.assertEqual((out["dodges"], out["punished"], out["clean"]), (1, 1, 0))
        frames[30]["pStrike"], frames[31]["pStrike"] = "None", "Hit"
        out = live_row([event], len(frames), frames)
        self.assertEqual((out["dodges"], out["punished"], out["clean"]), (1, 0, 1))

    def test_truncated_dodge_not_clean(self):
        frames = trace(30)
        event = dodge(frames)
        frames[10]["pStrike"] = "Dodged"
        out = live_row([event], len(frames), frames)
        self.assertEqual((out["unfinished"], out["clean"]), (1, 0))

    def test_counter_needs_local_origin_and_perfect(self):
        frames = trace()
        event = dodge(frames)
        frames[10].update(pStrike="Dodged", perfect="True")
        frames[11]["localAttack"] = "perfect_reply"
        attack = strike(12)
        out = live_row([event, attack], len(frames), frames)
        self.assertEqual((out["perfect"], out["counter"], out["counterHits"]), (1, 1, 1))
        with self.assertRaisesRegex(ValueError, "attribution"):
            live_row([event, dict(attack, originPlan=3)], len(frames), frames)
        frames[10]["perfect"] = "False"
        with self.assertRaisesRegex(ValueError, "counter without"):
            live_row([event, attack], len(frames), frames)

    def test_unreadable_or_unreported(self):
        frames = trace()
        event = dodge(frames)
        with self.assertRaisesRegex(ValueError, "unreported"):
            live_row([], len(frames), frames)
        frames[10]["seenFrom"] = "4"  # 140 ms
        with self.assertRaisesRegex(ValueError, "premature"):
            live_row([event], len(frames), frames)
        frames[10].update(seenFrom="1", recognized="False")
        with self.assertRaisesRegex(ValueError, "premature"):
            live_row([event], len(frames), frames)

    def test_schedule_only_uses_closed_examples(self):
        rows = [strike(t, True) for t in (30, 120, 210)]
        w = dict(first="30", second="120", third="210", trigger="interval", committed="294",
                 expected="300", scheduled="306", choice="step", applied="306")
        self.assertEqual(check_forecasts([w], rows), {306})
        with self.assertRaisesRegex(ValueError, "changed"):
            check_forecasts([dict(w, scheduled="305")], rows)
        with self.assertRaisesRegex(ValueError, "independent"):
            check_forecasts([w], rows[:2])
        rows[0]["firstResult"] = "Miss"
        with self.assertRaisesRegex(ValueError, "independent"):
            check_forecasts([w], rows)

    def test_only_one_probe_without_an_exchange(self):
        frames = trace(400)
        frames[270]["localAttack"] = "opening_probe"
        shot = strike(271)
        self.assertEqual(live_row([shot], len(frames), frames)["probes"], 1)
        with self.assertRaisesRegex(ValueError, "opening probe"):
            live_row([strike(2, True), shot], len(frames), frames)
        frames[320]["localAttack"] = "opening_probe"
        with self.assertRaisesRegex(ValueError, "opening probe"):
            live_row([shot, strike(321)], len(frames), frames)


if __name__ == "__main__":
    unittest.main()
