"""Read-only local dashboard for a Demons Within telemetry database."""

import argparse
import gzip
import http.client
import ipaddress
import json
from contextlib import closing
from datetime import datetime, timezone
from functools import lru_cache
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import sqlite3
from urllib.parse import urlsplit

from duel_telemetry_server import ID
from duel_response_replay import metrics, replay

ASSETS = Path(__file__).with_name("duel_dashboard")
STATIC = {
    "/": ("index.html", "text/html; charset=utf-8"),
    "/dashboard.css": ("dashboard.css", "text/css; charset=utf-8"),
    "/dashboard.js": ("dashboard.js", "text/javascript; charset=utf-8"),
}


def open_database(path):
    database = sqlite3.connect(path.as_uri() + "?mode=ro", uri=True, timeout=3)
    database.row_factory = sqlite3.Row
    return database


@lru_cache(maxsize=24)
def payload_summary(payload):
    record = json.loads(gzip.decompress(payload))
    logic = [item for item in record["llm"] if isinstance(item, dict)]
    return {
        "platform": "Web" if record.get("platform") == "web" else "Windows",
        "mode": record.get("modeAtExport"),
        "validationRun": record.get("validationRun") is True,
        "seconds": round(record["step"] * record["fixedStepSeconds"], 1),
        "inputCount": len(record["input"]),
        "llmCount": len(logic),
        "modelChoices": sum(item.get("kind") == "selected" for item in logic),
        "llmActions": sum(isinstance(item, dict) and item.get("source") == "LLM"
                          and item.get("branchState") != "selected" for item in record["opponentBehaviors"]),
    }


def summarize(row):
    return {
        "id": row["match_id"], "receivedAt": row["received_at"],
        "outcome": row["outcome"], "arena": row["arena"], "version": row["version"],
        **payload_summary(row["payload"]),
    }


def details(row):
    record = json.loads(gzip.decompress(row["payload"]))
    responses = list(replay(record))
    return {
        **summarize(row),
        "playerHealth": record["playerHealth"], "playerMaxHealth": record["playerMaxHealth"],
        "demonHealth": record["demonHealth"], "demonMaxHealth": record["demonMaxHealth"],
        "exitReason": record.get("exitReason"),
        "rulesVersion": record.get("rulesVersion"),
        "responseReplay": responses,
        "responseMetrics": metrics(responses),
        "droppedOpportunities": record.get("droppedOpportunities", 0),
        "input": recent_fields(record["input"], 12, ("step", "action", "phase", "movement")),
        "decisions": recent_fields(record["llm"], 16,
                                  ("step", "kind", "goal", "branches", "tactic", "reason", "latencyMs")),
        "actions": recent_fields(record["opponentBehaviors"], 12,
                                ("step", "source", "move", "style", "clip", "branchState")),
    }


def recent_fields(events, limit, fields):
    return [{field: event.get(field) for field in fields}
            for event in events[-limit:] if isinstance(event, dict)]


def receiver_status(address):
    if address is None:
        return None
    connection = http.client.HTTPConnection(*address, timeout=.5)
    try:
        connection.request("GET", "/health")
        response = connection.getresponse()
        return response.status == 200 and json.loads(response.read(1024)).get("ok") is True
    except (OSError, ValueError, AttributeError, http.client.HTTPException):
        return False
    finally:
        connection.close()


class Dashboard(BaseHTTPRequestHandler):
    def send(self, code, data, content_type):
        self.send_response(code)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("X-Frame-Options", "DENY")
        self.send_header("Content-Security-Policy",
                         "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; frame-ancestors 'none'")
        self.end_headers()
        self.wfile.write(data)

    def send_json(self, code, value):
        self.send(code, json.dumps(value, ensure_ascii=False, separators=(",", ":")).encode("utf-8"),
                  "application/json; charset=utf-8")

    def do_GET(self):
        port = self.server.server_port
        if self.headers.get("Host") not in (f"127.0.0.1:{port}", f"localhost:{port}"):
            self.send_json(403, {"error": "local dashboard only"})
            return
        route = urlsplit(self.path).path
        if route in STATIC:
            name, content_type = STATIC[route]
            self.send(200, (ASSETS / name).read_bytes(), content_type)
            return

        try:
            with closing(open_database(self.server.database)) as database:
                if route == "/api/overview":
                    self.overview(database)
                    return
                match_id = route.removeprefix("/api/matches/")
                if route.startswith("/api/matches/") and ID.fullmatch(match_id):
                    row = database.execute("SELECT * FROM matches WHERE match_id=?", (match_id,)).fetchone()
                    if row is not None:
                        self.send_json(200, details(row))
                        return
        except sqlite3.Error:
            self.send_json(503, {"error": "database temporarily unavailable"})
            return
        self.send_json(404, {"error": "not found"})

    def overview(self, database):
        outcomes = {row["outcome"]: row["count"] for row in database.execute(
            "SELECT outcome, COUNT(*) AS count FROM matches GROUP BY outcome")}
        rows = database.execute("SELECT * FROM matches ORDER BY rowid DESC LIMIT 30").fetchall()
        self.send_json(200, {
            "updatedAt": datetime.now(timezone.utc).isoformat(),
            "receiverOnline": receiver_status(self.server.receiver),
            "totals": {
                "received": sum(outcomes.values()),
                **{key: outcomes.get(key, 0) for key in ("win", "loss", "draw", "abandoned")},
            },
            "matches": [summarize(row) for row in rows],
        })


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--db", type=Path, required=True)
    parser.add_argument("--port", type=int, default=8766)
    parser.add_argument("--receiver-host", type=ipaddress.IPv4Address)
    parser.add_argument("--receiver-port", type=int, default=8765)
    args = parser.parse_args()
    database = args.db.resolve(strict=True)
    with closing(open_database(database)) as check:
        check.execute("SELECT 1 FROM matches LIMIT 1")
    with ThreadingHTTPServer(("127.0.0.1", args.port), Dashboard) as server:
        server.database = database
        server.receiver = (str(args.receiver_host), args.receiver_port) if args.receiver_host is not None else None
        print(f"Local playtest dashboard: http://127.0.0.1:{server.server_port}/", flush=True)
        server.serve_forever()


if __name__ == "__main__":
    main()
