import tempfile
import unittest
from pathlib import Path

from duel_break_review import indexed


class TrialGridTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)

    def read(self, rows):
        (self.root / "sample.csv").write_text("mode,delay,damage\n" + rows, encoding="utf-8-sig")
        return indexed(self.root, "sample", "mode delay", [("guard", "1"), ("guard", "2")])

    def test_out_of_order(self):
        rows = self.read("guard,2,0\nguard,1,24\n")
        self.assertEqual(rows["guard", "1"]["damage"], "24")

    def test_duplicate(self):
        with self.assertRaisesRegex(ValueError, "duplicate"):
            self.read("guard,1,0\nguard,1,24\nguard,2,0\n")

    def test_wrong_case(self):
        with self.assertRaisesRegex(ValueError, "incomplete"):
            self.read("guard,1,0\nattack,2,24\n")
