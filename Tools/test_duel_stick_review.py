"""Mutation tests for physical movement, rechecks, and causal follow-up links."""
import unittest

from duel_stick_review import BLINK, animation, check_paths, check_releases, release_inputs, release_path


def route():
    source = dict(id=1, step=2, player=True, attack=True)
    trace = dict(planId=2, tactic="chase_far", inputSteps=10, movedSteps=8, moved=.16, commanded=.20,
                 firstStep=28, lastStep=35, endedAt=38, path=.53, setupSeconds=.04, minPower=0, maxPower=.72,
                 pauses=0, resumes=0, continuedFrom=0, followedBy=3, afterAttack=39, followResult="Hit", followDamage=17)
    order = dict(id=2, step=23, player=True, attack=False, spacingOf=2, observedMs=140, travel=trace,
                 selection=dict(tactic="chase_far"), appliedAt=27, usedAt=28, linkedDamage=0)
    strike = dict(id=3, step=39, player=False, attack=True, followedTravel=2, strike="Hit", damage=17)
    return [source, order, strike]


class StickReview(unittest.TestCase):
    def test_physical_receipt(self):
        self.assertEqual(check_paths(route()), [])
        for field, value in (("firstStep", 26), ("path", 0), ("minPower", -1), ("moved", .2),
                             ("setupSeconds", .1), ("resumes", 1), ("continuedFrom", 2), ("followDamage", 24)):
            with self.subTest(field=field):
                rows = route()
                rows[1]["travel"][field] = value
                self.assertTrue(check_paths(rows))

    def test_single_recheck(self):
        rows = route()
        rows.append(dict(id=4, step=42, spacingOf=2, player=True, attack=False, observedMs=200))
        self.assertTrue(check_paths(rows))
        rows = route()
        rows[1]["attack"] = True
        self.assertTrue(check_paths(rows))

    def test_no_duplicate_damage(self):
        rows = route()
        rows[1]["linkedDamage"] = 17
        self.assertTrue(check_paths(rows))
        rows = route()
        rows[-1]["step"] = 62
        rows[1]["travel"]["afterAttack"] = 62
        self.assertTrue(check_paths(rows))

    def test_blink_requires_actual_asset(self):
        order = dict(id=1, step=10, selection=dict(tactic=BLINK), usedAt=30, player=True, attack=True)
        strike = dict(id=2, step=30, attack=True, player=False, originPlan=1, asset="BlinkStrike")
        self.assertEqual(check_paths([order, strike]), [])
        strike["originPlan"] = 0
        self.assertTrue(check_paths([order, strike]))

    def test_guard_prediction_requires_history_and_physical_contact(self):
        frames = [dict(step=i, target="Ready" if i >= 99 else "Guard",
                       phase="Guard" if i >= 106 else "Ready") for i in range(87, 124)]
        moves = [dict(step=i, firstImpact=i + 14, asset="Delayed", player=True, attack=True,
                      strike="Hit" if i < 100 else "Guarded") for i in (19, 62, 109)]
        w = dict(trigger="Guard", second=19, third=62, pose=100, expected=109, committed=106,
                 plan=0, applied=106, actual=109, contact=123, choice="guard", result="Guarded", outcome="covered")
        self.assertFalse(check_releases([w], frames, moves))
        for change in (dict(second=62), dict(third=64), dict(committed=105), dict(committed=109),
                       dict(plan=1), dict(choice="step"), dict(applied=0), dict(contact=122), dict(actual=111)):
            self.assertTrue(check_releases([dict(w, **change)], frames, moves), change)
        self.assertTrue(check_releases([w, w], frames, moves))
        self.assertTrue(check_releases([w], frames[1:], moves))
        dodge = dict(w, plan=7, choice="step", result="Dodged", scheduled=116, applied=116)
        owner = dict(id=7, player=True, attack=False, step=87, appliedAt=92, usedAt=116,
                     selection=dict(tactic="step_on_beat"))
        frames[29]["phase"] = "Dodge"
        moved = moves[:2] + [dict(moves[2], strike="Dodged")]
        self.assertFalse(check_releases([dodge], frames, moved + [owner]))
        self.assertTrue(check_releases([dodge], frames, moved + [dict(owner, usedAt=105)]))
        self.assertTrue(check_releases([dict(dodge, scheduled=115)], frames, moved + [owner]))
        frames[29]["phase"] = "Guard"
        moves[1]["firstImpact"] = 107
        self.assertTrue(check_releases([w], frames, moves))

    def test_continuous_stride_vs_interruption(self):
        def steps(*phases):
            return [dict(phase="Ready" if p else "Stagger", wants="True", phaseAnim=p, stride="True") for p in phases]
        self.assertEqual(animation(steps("Start", "Start", "Loop", "", "Start"))["restarts"], 0)
        self.assertEqual(animation(steps("Start", "Loop", "Start"))["restarts"], 1)
        self.assertEqual(animation(steps("Loop", "Stop", "Loop"))["drops"], 1)

    def test_release_uses_both_ends_of_ground_contact(self):
        def tick(t, height, travel):
            return dict(hz="30", time=t, rootTravel=.04, leftY=height,
                        leftSlide=travel, rightY=.12, rightSlide=.32)
        distance, slip, high = release_path([tick(-.033, .07, .21), tick(0, .07, .05), tick(.033, .12, .12)])
        self.assertAlmostEqual(distance, .08)
        self.assertAlmostEqual(slip, .03)
        self.assertAlmostEqual(high, 1/30)

    def test_release_moves_require_visible_evidence(self):
        action = dict(action="guard", initial="Stop", accepted="True", hz="30", sign="1", gait="Walk", delay="1")
        rows = [dict(action, id="0", step=str(i), order="guard", root="0", hidden="False") for i in range(4)]
        self.assertFalse(release_inputs([action], rows))
        rows[1]["root"] = ".12"
        self.assertTrue(release_inputs([action], rows))
        action["action"] = "quick"
        for row in rows:
            row["order"] = "quick"
        rows[1]["root"] = "1.50"
        self.assertTrue(release_inputs([action], rows))
        rows[0]["hidden"] = "True"
        self.assertFalse(release_inputs([action], rows))
        self.assertTrue(release_inputs([action], rows[:-1]))
        action["accepted"] = "False"
        self.assertTrue(release_inputs([action], rows))
