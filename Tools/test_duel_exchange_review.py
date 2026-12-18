import unittest

from duel_exchange_review import side_result, summarize


def fixture():
    return dict(modeAtExport="LLM", rulesVersion="builtin", outcome="unfinished",
                step=125, fixedStepSeconds=.02, playerHealth=300, demonHealth=300,
                droppedStrikes=0, droppedLaunches=0, droppedPredictions=0,
                droppedOpponentBehaviors=0, droppedModelEvents=0, opponentBehaviors=[],
                strikes=[], launches=[], llm=[])


class Exchanges(unittest.TestCase):
    def test_quiet_window_has_no_fabricated_rates(self):
        info = summarize("quiet", fixture())
        self.assertEqual((info["launchCount"], info["requests"], info["links"]), (0, 0, 0))
        self.assertEqual((info["p90SelectedMs"], info["playerGapMeanCm"]), ("", ""))
        self.assertEqual(info["seconds"], 2.5)

    def test_applied_is_not_an_attack(self):
        fight = fixture()
        fight["llm"] = [dict(requestId=i, kind=k, latencyMs=ms) for i, k, ms in (
            (1, "request", 0), (1, "selected", 200), (1, "strategy_applied", 0),
            (1, "resumed", 0), (1, "strategy_applied", 0), (2, "request", 0),
            (2, "selected", 400), (3, "request", 0), (3, "rejected", 3000))]
        info = summarize("apply", fight)
        self.assertEqual((info["requests"], info["selected"], info["activated"]), (3, 2, 1))
        self.assertEqual((info["medianSelectedMs"], info["p90SelectedMs"]), (300, 400))
        self.assertEqual(info["modelStarts"], 0)

    def test_overlaps_do_not_mask_gaps_or_absent_poses(self):
        fight = fixture()
        for gap, held in ((-.5, True), (.3, True), (.6, False)):
            fight["strikes"].append(dict(attacker="Demon", result="Hit", lost=9,
                pose=dict(held=held, seen=True, gapMetres=gap)))
        fight["strikes"].extend([dict(attacker="Demon", result="Guarded", lost=3),
                                 dict(attacker="Player", result="Hit", lost=77)])
        info = side_result(fight, "Demon")
        self.assertEqual((info["hits"], info["damage"], info["chip"]), (3, 27, 3))
        self.assertEqual((info["captures"], info["gapsOver24"], info["gapMeanCm"]), (2, 1, 15))

    def test_truncated_defense_is_an_error(self):
        fight = fixture()
        fight["droppedLaunches"] = 1
        with self.assertRaisesRegex(ValueError, "droppedLaunches"):
            summarize("lost", fight)
