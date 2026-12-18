import unittest

from duel_slide_audit import verify


class SlideEvidence(unittest.TestCase):
    def setUp(self):
        self.row = dict(arm="once", slides=[14], playerSlides=[], eligible=[0],
                        sources=["Retreat"], steps=220)
        self.record = dict(droppedOpponentBehaviors=0, droppedInput=0, droppedStrikes=0,
                           validationRun=True, step=220, input=[], opponentBehaviors=[
                               dict(step=10, clip="", source="Local", move="slide", planId=0),
                               dict(step=14, clip="Slide", source="Local", move="slide", planId=0)])

    def test_proposals_do_not_count_as_starts(self):
        verify(self.row, self.record)
        self.record["opponentBehaviors"].pop()
        with self.assertRaises(ValueError):
            verify(self.row, self.record)

    def test_player_input_or_model_breaks_control(self):
        with self.assertRaises(ValueError):
            verify(self.row, dict(self.record, input=[dict(action="Dodge")]))
        self.record["opponentBehaviors"][1].update(source="LLM", planId=3)
        with self.assertRaises(ValueError):
            verify(self.row, self.record)

    def test_no_second_slide_without_new_exchange(self):
        self.record["opponentBehaviors"][0]["clip"] = "Slide"
        self.row.update(slides=[10, 14], sources=["Retreat", "Retreat"], eligible=[0, 0])
        with self.assertRaises(ValueError):
            verify(self.row, self.record)
        self.row["eligible"][1] = 1
        verify(self.row, self.record)
