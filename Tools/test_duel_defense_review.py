import unittest

from duel_defense_review import audit


def sample():
    return {
        "step": 155, "fixedStepSeconds": .02,
        "droppedLaunches": 0, "droppedStrikes": 0, "droppedOpponentBehaviors": 0,
        "droppedPredictions": 0, "droppedModelEvents": 0,
        "launches": [dict(start=110, end=119, version=6, clip="V", before="Ready",
                          response="", defense=0, recognized=0, readMs=221, threat=0,
                          result="Hit", lifted=True, knockout=False)],
        "strikes": [dict(step=119, clip="V", attacker="Player", space="GroundLaunch", result="Hit")],
        "predictions": [], "opponentBehaviors": [], "llm": [],
    }


def guard():
    record = sample()
    record["strikes"][0].update(result="Guarded")
    record["launches"][0].update(result="Guarded", lifted=False, response="Guard", defense=113)
    record["predictions"].append(dict(first=5, second=40, third=75, expected=110, committed=104,
                                      applied=113, actual=110, contact=119, outcome="covered", trigger="interval"))
    return record


class DefenseReview(unittest.TestCase):
    def test_hit_is_not_always_lift(self):
        record = sample()
        record["launches"][0].update(knockout=True, lifted=False)
        report, rows = audit(record)
        self.assertEqual({"Hit": 1}, report["results"])
        self.assertEqual((0, 1, 180), (report["lifts"], report["knockouts"], rows[0]["endOffsetMs"]))

    def test_commit_and_guard_are_separate(self):
        report, rows = audit(guard())
        self.assertEqual({"predicted": 1}, report["defense_timing"])
        self.assertEqual((-120, 60), (rows[0]["commitOffsetMs"], rows[0]["defenseOffsetMs"]))

    def test_simultaneous_hit_is_not_a_combo_window(self):
        r = sample()
        row = r["launches"][0]
        self.assertNotIn("trades", audit(r)[0])
        row.update(traded=True, followable=False)
        with self.assertRaisesRegex(ValueError, "Trade"):
            audit(r)
        r["strikes"].append(dict(attacker="Demon", result="Hit", step=119))
        report = audit(r)[0]
        self.assertEqual((1, 1, 0), (report["lifts"], report["trades"], report["linked_lifts"]))
        row["followable"] = True
        with self.assertRaisesRegex(ValueError, "linked lift"):
            audit(r)
        row["traded"] = False
        r["strikes"][-1]["step"] = 120
        self.assertEqual(1, audit(r)[0]["linked_lifts"])

    def test_guard_held_before_start(self):
        r = guard()
        r["launches"][0].update(before="Guard", defense=110)
        r["predictions"][0]["applied"] = 107
        self.assertEqual("predicted_and_held", audit(r)[1][0]["timing"])
        r["predictions"] = []
        self.assertEqual("already_defending", audit(r)[1][0]["timing"])

    def test_early_guard_without_evidence_requires_review(self):
        r = guard()
        r["predictions"] = []
        self.assertEqual("check_early_defense", audit(r)[1][0]["timing"])

    def test_copy_needs_a_completed_preceding_guard(self):
        r = guard()
        r["predictions"] = []
        row = r["launches"][0]
        row.update(defenseSource="mirror_guard", defenseEvidence=99, defenseConfirmed=107)
        self.assertEqual("copied_previous_guard", audit(r)[1][0]["timing"])
        row.update(defenseConfirmed=110)
        self.assertEqual("check_early_defense", audit(r)[1][0]["timing"])
        row.update(defenseConfirmed=106)
        with self.assertRaisesRegex(ValueError, "sustained"):
            audit(r)
        row.update(defenseConfirmed=114)
        with self.assertRaisesRegex(ValueError, "cue"):
            audit(r)

    def test_recognized_source_must_match_an_actual_threat(self):
        r = guard()
        r["predictions"] = []
        row = r["launches"][0]
        row.update(defenseSource="recognized", defenseEvidence=110, defenseConfirmed=113)
        with self.assertRaisesRegex(ValueError, "recognized threat"):
            audit(r)
        row.update(defense=118, defenseConfirmed=118, recognized=118, threat=118, readMs=155)
        self.assertEqual("after_recognition", audit(r)[1][0]["timing"])

    def test_spacing_does_not_clear_an_unexplained_early_move(self):
        r = guard()
        r["predictions"] = []
        r["launches"][0].update(defenseSource="recover_spacing", defenseEvidence=94)
        self.assertEqual("check_early_defense", audit(r)[1][0]["timing"])

    def test_no_response_to_a_future_move(self):
        r = guard()
        r["predictions"][0].update(committed=111)
        with self.assertRaisesRegex(ValueError, "Retrospective"):
            audit(r)
        r["predictions"][0].update(committed=104, third=105)
        with self.assertRaisesRegex(ValueError, "future"):
            audit(r)

    def test_visible_reaction_requires_completed_latency(self):
        r = guard()
        r["predictions"] = []
        r["launches"][0].update(recognized=112, threat=112)
        with self.assertRaisesRegex(ValueError, "instant"):
            audit(r)
        r["launches"][0].update(readMs=155, recognized=118, threat=118, defense=119)
        self.assertEqual("after_recognition", audit(r)[1][0]["timing"])

    def test_short_history_never_credited_as_a_full_round(self):
        r = guard()
        r["llm"].append(dict(kind="selected"))
        r["droppedModelEvents"] = 2
        self.assertIsNone(audit(r)[0]["model_selections"])
        r["droppedPredictions"] = 2
        with self.assertRaisesRegex(ValueError, "truncated"):
            audit(r)

    def test_missing_strike_or_duplicate_start(self):
        r = sample()
        r["launches"].append(r["launches"][0].copy())
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            audit(r)
        r["launches"].pop()
        r["strikes"].clear()
        with self.assertRaisesRegex(ValueError, "matching strike"):
            audit(r)

    def test_interrupted_not_counted_as_miss(self):
        r = sample()
        r["launches"][0].update(result="Interrupted", lifted=False)
        r["strikes"].clear()
        self.assertEqual({"Interrupted": 1}, audit(r)[0]["results"])

    def test_plan_selection_and_movement_arent_attacks(self):
        r = sample()
        r["llm"] = [dict(kind=k) for k in ("request", "selected", "strategy_applied", "used")]
        for state, number, clip in (("selected", 1, "copy"), ("started", 1, "copy"),
                                    ("", 0, "guard"), ("", 0, "")):
            r["opponentBehaviors"].append(dict(step=140, planId=4, segment=number, clip=clip,
                                               branchState=state))
        report, _ = audit(r)
        self.assertEqual(1, report["model_attack_starts"])


if __name__ == "__main__":
    unittest.main()

