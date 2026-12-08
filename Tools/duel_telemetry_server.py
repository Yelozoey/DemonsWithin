"""Receive Demons Within playtest rounds into a local SQLite database."""

import argparse
import gzip
import hmac
import io
import ipaddress
import json
import math
import os
import re
import sqlite3
from contextlib import closing
from datetime import datetime, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from zlib import error as ZlibError


MAX_COMPRESSED = 2 * 1024 * 1024
MAX_DECODED = 16 * 1024 * 1024
ID = re.compile(r"[0-9a-f]{32}")
EVENTS = ("input", "llm", "opponentBehaviors", "strikes", "opportunities")
MATCHES_TABLE = """
CREATE TABLE matches (
    match_id TEXT PRIMARY KEY, client_id TEXT NOT NULL,
    occurred_at TEXT NOT NULL, received_at TEXT NOT NULL,
    outcome TEXT NOT NULL CHECK (outcome IN ('win','loss','draw','abandoned')),
    arena TEXT NOT NULL, version TEXT NOT NULL, payload BLOB NOT NULL
)
"""


def connect(path):
    connection = sqlite3.connect(path, timeout=8)
    connection.row_factory = sqlite3.Row
    return connection


def initialize(db):
    db.execute("PRAGMA journal_mode=WAL")
    with db:
        db.execute("BEGIN IMMEDIATE")
        version = db.execute("PRAGMA user_version").fetchone()[0]
        if version == 1:
            return
        if version != 0:
            raise RuntimeError(f"Unsupported match database version: {version}")
        previous = db.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='matches'").fetchone()
        if previous:
            db.execute("ALTER TABLE matches RENAME TO matches_previous")
        db.execute(MATCHES_TABLE)
        if previous:
            db.execute("INSERT INTO matches (rowid, match_id, client_id, occurred_at, received_at, outcome, arena, version, payload) "
                       "SELECT rowid, match_id, client_id, occurred_at, received_at, outcome, arena, version, payload FROM matches_previous")
            db.execute("DROP TABLE matches_previous")
        db.execute("CREATE INDEX matches_by_client ON matches(client_id, outcome)")
        db.execute("PRAGMA user_version=1")


def reject_constant(value):
    raise ValueError("invalid JSON number: " + value)


def decode(compressed):
    with gzip.GzipFile(fileobj=io.BytesIO(compressed)) as archive:
        raw = archive.read(MAX_DECODED + 1)
    if len(raw) > MAX_DECODED:
        raise OverflowError
    match = json.loads(raw.decode("utf-8"), parse_constant=reject_constant)
    validate_match(match)
    return match, raw


def validate_match(match, *, web=False):
    if not isinstance(match, dict) or match.get("schemaVersion") != 3:
        raise ValueError("unknown schema")
    for field in ("matchId", "clientId"):
        if not isinstance(match.get(field), str) or not ID.fullmatch(match[field]):
            raise ValueError("invalid id")
    for field in ("arena", "gameVersion", "finishedUtc"):
        if not isinstance(match.get(field), str) or not 1 <= len(match[field]) <= 128:
            raise ValueError("invalid metadata")
    for field in ("step", "playerHealth", "demonHealth", "playerMaxHealth", "demonMaxHealth"):
        value = match.get(field)
        if type(value) is not int or not 0 <= value <= 10_000_000:
            raise ValueError("invalid combat number")
    for side in ("player", "demon"):
        maximum = match[side + "MaxHealth"]
        if maximum <= 0 or match[side + "Health"] > maximum:
            raise ValueError("invalid health")
    player, demon = match["playerHealth"], match["demonHealth"]
    expected = "abandoned" if player and demon else "win" if player else "loss" if demon else "draw"
    if match.get("outcome") != expected:
        raise ValueError("result does not match health")
    exit_reason = match.get("exitReason")
    if expected == "abandoned":
        reasons = ("menu", "quit", "reset", "page_closed", "web_timeout") if web else ("menu", "quit")
        if exit_reason not in reasons or match["step"] == 0:
            raise ValueError("invalid abandoned round")
    elif exit_reason not in (None, ""):
        raise ValueError("settled round has an exit reason")
    tick = match.get("fixedStepSeconds")
    if type(tick) not in (float, int) or not 0 < tick <= 1 or not math.isfinite(tick):
        raise ValueError("invalid tick length")
    for field in EVENTS:
        if not isinstance(match.get(field), list):
            raise ValueError("invalid event arrays")


class Receiver(BaseHTTPRequestHandler):
    def allowed(self):
        subnet = getattr(self.server, "allowed_subnet", None)
        if subnet is None or ipaddress.ip_address(self.client_address[0]) in subnet:
            return True
        self.reply(403, {"error": "outside the playtest subnet"})
        return False

    def setup(self):
        super().setup()
        self.connection.settimeout(10)

    def reply(self, status, body):
        data = json.dumps(body, separators=(",", ":")).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        if not self.allowed():
            return
        self.reply(200, {"ok": True}) if self.path == "/health" else self.reply(404, {"error": "not found"})

    def do_POST(self):
        if not self.allowed():
            return
        if self.path != "/v1/matches":
            self.reply(404, {"error": "not found"})
            return
        supplied = self.headers.get("Authorization", "").encode("utf-8")
        if not hmac.compare_digest(supplied, self.server.authorization):
            self.reply(401, {"error": "unauthorized"})
            return
        if self.headers.get("Content-Encoding") != "gzip" or self.headers.get_content_type() != "application/json":
            self.reply(400, {"error": "expected gzip application/json"})
            return
        try:
            size = int(self.headers.get("Content-Length", "0"))
            if not 0 < size <= MAX_COMPRESSED:
                raise OverflowError
            compressed = self.rfile.read(size)
            if len(compressed) != size:
                raise ValueError("incomplete body")
            match, raw = decode(compressed)
        except OverflowError:
            self.reply(413, {"error": "recording too large or missing"})
            return
        except (ValueError, UnicodeError, RecursionError, EOFError, OSError, ZlibError):
            self.reply(422, {"error": "invalid recording"})
            return

        try:
            with closing(connect(self.server.database)) as db, db:
                added = db.execute(
                    """INSERT INTO matches VALUES (?,?,?,?,?,?,?,?) ON CONFLICT(match_id) DO NOTHING""",
                    (match["matchId"], match["clientId"], match["finishedUtc"],
                     datetime.now(timezone.utc).isoformat(), match["outcome"],
                     match["arena"], match["gameVersion"], compressed),
                ).rowcount == 1
                if not added:
                    existing = db.execute("SELECT payload FROM matches WHERE match_id=?", (match["matchId"],)).fetchone()
                    if gzip.decompress(existing["payload"]) != raw:
                        self.reply(409, {"error": "match id already exists"})
                        return
        except sqlite3.Error:
            self.reply(503, {"error": "temporarily unavailable"})
            return
        self.reply(201 if added else 200, {"stored": True, "duplicate": not added})

    def log_message(self, format, *args):
        print(f"{self.log_date_time_string()} {format % args}", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--db", required=True, type=Path)
    actions = parser.add_subparsers(dest="action", required=True)
    serve = actions.add_parser("serve")
    serve.add_argument("--host", default="127.0.0.1", help="specific IPv4 interface")
    serve.add_argument("--port", default=8765, type=int)
    serve.add_argument("--allow-subnet", type=ipaddress.IPv4Network, help="CIDR of accepted IPv4 clients")
    export = actions.add_parser("export")
    export.add_argument("--out", required=True, type=Path)
    actions.add_parser("stats")
    args = parser.parse_args()
    if args.action == "serve":
        token = os.environ.get("DEMONS_TELEMETRY_TOKEN", "").strip()
        if len(token) < 20 or not token.isascii():
            raise SystemExit("Set DEMONS_TELEMETRY_TOKEN to a shared ASCII token of at least 20 characters.")
        host = str(ipaddress.IPv4Address(args.host))
        args.db.parent.mkdir(parents=True, exist_ok=True)
        with closing(connect(args.db)) as db:
            initialize(db)
        with ThreadingHTTPServer((host, args.port), Receiver) as server:
            server.authorization = ("Bearer " + token).encode("utf-8")
            server.database = args.db
            server.allowed_subnet = args.allow_subnet
            print(f"Listening on {host}:{args.port}", flush=True)
            server.serve_forever()
        return

    if not args.db.is_file():
        raise SystemExit("Match database does not exist.")
    with closing(connect(args.db)) as db:
        if args.action == "stats":
            rows = db.execute("SELECT client_id, outcome, COUNT(*) AS rounds FROM matches GROUP BY client_id, outcome")
            print(json.dumps([dict(row) for row in rows], indent=2))
        else:
            with args.out.open("x", encoding="utf-8", newline="\n") as output:
                for row in db.execute("SELECT payload FROM matches ORDER BY received_at, match_id"):
                    match = json.loads(gzip.decompress(row["payload"]))
                    output.write(json.dumps(match, ensure_ascii=False, separators=(",", ":")) + "\n")


if __name__ == "__main__":
    main()
