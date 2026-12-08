"""Persist Web round checkpoints beside the Windows receiver's existing records."""

from contextlib import closing
from datetime import datetime, timezone
import gzip
import json
from pathlib import Path
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from duel_telemetry_server import ID, connect, reject_constant, validate_match


LEASE_SECONDS = 45
MAX_BODY = 4 * 1024 * 1024


class RoundConflict(ValueError):
    pass


def encoded(match):
    body = json.dumps(match, ensure_ascii=False, separators=(",", ":"), allow_nan=False)
    return gzip.compress(body.encode("utf-8"), compresslevel=1, mtime=0)


def unpack(payload):
    return json.loads(gzip.decompress(payload))


class WebRounds:
    def __init__(self, database):
        self.database = database.resolve(strict=True)
        with closing(connect(self.database)) as db, db:
            db.execute("SELECT 1 FROM matches LIMIT 1")
            db.execute("""CREATE TABLE IF NOT EXISTS web_checkpoints (
                match_id TEXT PRIMARY KEY, client_id TEXT NOT NULL, step INTEGER NOT NULL,
                saved_at REAL NOT NULL, payload BLOB NOT NULL)""")

    def store(self, raw, final):
        match = json.loads(raw, parse_constant=reject_constant)
        validate_match(match, web=True)
        if match.get("platform") != "web" or (not final and match["outcome"] != "abandoned"):
            raise ValueError("invalid Web record")
        # Older running dashboards already expose gameVersion without a schema change.
        if not match["gameVersion"].startswith("web-"):
            match["gameVersion"] = "web-" + match["gameVersion"][:124]
        payload = encoded(match)
        with closing(connect(self.database)) as db, db:
            db.execute("BEGIN IMMEDIATE")
            saved = db.execute("SELECT payload FROM matches WHERE match_id=?", (match["matchId"],)).fetchone()
            if saved:
                previous = unpack(saved["payload"])
                if previous.get("platform") != "web" or previous["clientId"] != match["clientId"]:
                    raise RoundConflict("round belongs to another client")
                if previous["outcome"] != "abandoned" or match["step"] < previous["step"]:
                    return
                if match["outcome"] == "abandoned" and match["step"] == previous["step"] and (
                        previous.get("exitReason") != "web_timeout" or not final):
                    return

            checkpoint = db.execute("SELECT client_id, step FROM web_checkpoints WHERE match_id=?",
                                    (match["matchId"],)).fetchone()
            if checkpoint and checkpoint["client_id"] != match["clientId"]:
                raise RoundConflict("checkpoint belongs to another client")
            if checkpoint and match["step"] < checkpoint["step"]:
                return
            if final:
                self.finish(db, match, payload)
            else:
                db.execute("""INSERT INTO web_checkpoints VALUES (?,?,?,?,?)
                    ON CONFLICT(match_id) DO UPDATE SET step=excluded.step,
                    saved_at=excluded.saved_at, payload=excluded.payload""",
                    (match["matchId"], match["clientId"], match["step"], time.time(), payload))

    @staticmethod
    def finish(db, match, payload):
        db.execute("""INSERT INTO matches VALUES (?,?,?,?,?,?,?,?)
            ON CONFLICT(match_id) DO UPDATE SET occurred_at=excluded.occurred_at,
            received_at=excluded.received_at,outcome=excluded.outcome,payload=excluded.payload""",
            (match["matchId"], match["clientId"], match["finishedUtc"], datetime.now(timezone.utc).isoformat(),
             match["outcome"], match["arena"], match["gameVersion"], payload))
        db.execute("DELETE FROM web_checkpoints WHERE match_id=?", (match["matchId"],))

    def close(self, raw):
        marker = json.loads(raw)
        if not isinstance(marker, dict) or any(not isinstance(marker.get(field), str) or not ID.fullmatch(marker[field])
                                               for field in ("matchId", "clientId")):
            raise ValueError("invalid Web close marker")
        with closing(connect(self.database)) as db, db:
            db.execute("BEGIN IMMEDIATE")
            row = db.execute("SELECT payload FROM web_checkpoints WHERE match_id=? AND client_id=?",
                             (marker["matchId"], marker["clientId"])).fetchone()
            if row:
                match = unpack(row["payload"])
                self.finish(db, match, row["payload"])

    def expire(self):
        with closing(connect(self.database)) as db, db:
            db.execute("BEGIN IMMEDIATE")
            rows = db.execute("SELECT payload FROM web_checkpoints WHERE saved_at<=? LIMIT 30",
                              (time.time() - LEASE_SECONDS,)).fetchall()
            for row in rows:
                match = unpack(row["payload"])
                match["exitReason"] = "web_timeout"
                self.finish(db, match, encoded(match))
