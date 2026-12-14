"""Small, offline regressions for pairing, held-out evaluation and editor artifacts."""
from contextlib import closing, redirect_stdout
import gzip
import io
import json
from pathlib import Path
import sqlite3
from tempfile import TemporaryDirectory
import unittest

from duel_batch_report import compare_choices
from duel_holdout import held_out, valid
from duel_response_replay import split_by_client
from duel_replay_view import make_view


GOALS = [{"goal": "pursue", "branches": ["chase", "slide"], "evidence": [1, 16]},
         {"goal": "pressure", "branches": ["quick", "delay"], "evidence": []}]
REQUEST = {"requestId": 1, "kind": "request", "step": 150, "window": 1,
           "contextJson": json.dumps({"toStep": 150, "goals": GOALS})}
CHOICE = {**REQUEST, "kind": "selected", "step": 163, **GOALS[0]}


class PairingTests(unittest.TestCase):
    def test_reply_step_and_membership(self):
        pair, = compare_choices([REQUEST, CHOICE])
        self.assertEqual((pair["requestStep"], pair["replyStep"]), (150, 163))
        for change in ({"step": 100}, {"window": 2}, {"branches": ["quick", "slide"]},
                       {"branches": ["chase", "chase"]}):
            with self.assertRaises(ValueError):
                compare_choices([REQUEST, {**CHOICE, **change}])

    def test_ollama_reply_must_belong_to_one_goal(self):
        answer = {"goal": "pursue", "branches": ["slide", "chase"]}
        self.assertTrue(valid(answer, GOALS))
        for change in ({"note": ""}, {"goal": "pressure"}, {"branches": ["slide", "slide"]},
                       {"branches": ["slide", "quick"]}, {"branches": "slide"}, {"goal": []}):
            self.assertFalse(valid({**answer, **change}, GOALS))

    def test_fixture_mismatch(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            for name, payload in {
                "switch": {"rulesVersion": "controlled", "modeAtExport": "LLM"},
                "window-Retreat": {"goals": GOALS},
                "branches": {"before": {"step": 55}, "prefixTicks": 1},
                "replay": {"frames": [{"step": 20}]}
            }.items():
                (root / (name + ".json")).write_text(json.dumps(payload), encoding="utf8")
            with self.assertRaisesRegex(ValueError, "Mismatched replay"):
                make_view(root)

    def test_split_and_replay(self):
        with TemporaryDirectory() as folder, closing(sqlite3.connect(":memory:")) as db:
            db.execute("CREATE TABLE matches(payload BLOB)")
            event = {"status": "Eligible", "distance": "Near", "opener": "Quick",
                     "clip": "test", "response": "Retreat", "startStep": 1, "endStep": 9}
            for i, change in enumerate([{}, {}, {}, {"validationRun": True}, {"droppedInput": 1},
                                         {"outcome": "abandoned"}]):
                game = {"clientId": str(i % 2), "matchId": str(i), "outcome": "win",
                        "fixedStepSeconds": .02, "opportunities": [event], "llm": [REQUEST], **change}
                db.execute("INSERT INTO matches VALUES (?)", (gzip.compress(json.dumps(game).encode()),))
            split = Path(folder) / "test"
            with redirect_stdout(io.StringIO()):
                split_by_client(db, split)
            train, test = [[json.loads(line) for line in (split / name).read_text(encoding="utf8").splitlines()]
                           for name in ("train.jsonl", "evaluation.jsonl")]
            self.assertFalse({r["group"] for r in train} & {r["group"] for r in test})
            self.assertEqual({r["matchId"] for r in train + test}, {"0", "1", "2"})
            for record in train + test:
                self.assertFalse(record["labels"].keys() & record["observation"].keys())
                self.assertEqual(record["labels"]["actual"], "Retreat")
            self.assertEqual({m for m, _, _ in held_out(db, split)}, {r["matchId"] for r in test})
            (split / "evaluation.jsonl").write_bytes((split / "train.jsonl").read_bytes())
            with self.assertRaisesRegex(ValueError, "overlaps"):
                list(held_out(db, split))


if __name__ == "__main__":
    unittest.main()
