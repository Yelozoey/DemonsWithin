import csv
import io
import json
import tempfile
import unittest
from contextlib import redirect_stdout
from pathlib import Path

from duel_mirror_review import review


class MirrorAuditTest(unittest.TestCase):
    def setUp(self):
        self.row = dict(mode='live', script='resume', steps=980,
                        playerOpeners=2, demonOpeners=2, demonStarts=2,
                        firstPlayer=201, firstDemon=231, lastPlayer=700, lastDemon=734,
                        requests=1, selected=1, lateStarts=0, lateChase=0)
        self.summary = dict(playerOpeners=2, demonOpeners=2, demonStarts=2,
                            firstPlayerStep=201, firstDemonStep=231, lastPlayerStep=700, lastDemonStep=734)
        self.events = [
            dict(kind='mirror_open'),
            dict(kind='request', step=201,
                 modelContext=json.dumps(dict(mirror=dict(openers=1, gapMs=0, chainLimit=1))),
                 contextJson=json.dumps(dict(mirror=dict(playerOpeners=1, gapMs=0, chainLimit=1)))),
            dict(kind='selected'), dict(kind='mirror_pause'),
            dict(kind='mirror_open'), dict(kind='mirror_pause')]

    def audit(self):
        with tempfile.TemporaryDirectory() as root, redirect_stdout(io.StringIO()):
            path = Path(root)
            with (path / 'mirror.csv').open('w', newline='', encoding='utf8') as output:
                writer = csv.DictWriter(output, self.row.keys())
                writer.writeheader()
                writer.writerow(self.row)
            (path / 'live-resume.json').write_text(json.dumps(dict(
                validationRun=True, step=980, mirror=self.summary, llm=self.events)), encoding='utf8')
            review(path)

    def test_two_exchanges(self):
        self.audit()

    def test_early_request(self):
        self.events[1]['step'] = 200
        with self.assertRaisesRegex(ValueError, 'idle request'):
            self.audit()

    def test_stale_plan(self):
        self.row['lateChase'] = 1
        with self.assertRaisesRegex(ValueError, 'late pursuit'):
            self.audit()

    def test_count_drift(self):
        self.summary['demonStarts'] += 1
        with self.assertRaisesRegex(ValueError, 'demonStarts'):
            self.audit()

    def test_wrong_context(self):
        self.events[1]['modelContext'] = json.dumps(dict(mirror=dict(openers=1, gapMs=0, chainLimit=3)))
        with self.assertRaisesRegex(ValueError, 'wrong rhythm'):
            self.audit()
