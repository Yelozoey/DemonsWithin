"""Serve the Demons Within Web build and its same-origin, LAN-only tactics endpoint."""

import argparse
import functools
from http.client import HTTPConnection, HTTPException
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
import ipaddress
import json
import logging
from pathlib import Path
import sqlite3
import threading
import time
from urllib.parse import urlsplit

from cryptography.exceptions import InvalidSignature
from web_content import WebContent
from web_rounds import MAX_BODY, RoundConflict, WebRounds


MODEL = "qwen2.5:1.5b"
THINKING_MODEL = "qwen3:0.6b"
THINKING_LANGUAGE = "推理全文都用简体中文。用一句话写出最重要的观察和选招理由，然后马上输出战术 JSON。JSON 的键名和候选标识原样保留。"
MAX_REQUEST = 32768
MAX_REPLY = 32768
CHAT = "/api/duel/chat/completions"
THINKING_CHAT = "/api/duel/debug/thinking"
STATUS = "/api/duel/status"
CONTENT = "/api/duel/content/"
ROUNDS = "/api/duel/matches"
INFERENCE_BUDGET = 2.8


class Gateway:
    def __init__(self, port):
        self.port = port
        self.slot = threading.BoundedSemaphore(1)
        self.ready = threading.Event()

    def request(self, method, path, payload, timeout):
        connection = HTTPConnection("127.0.0.1", self.port, timeout=timeout)
        try:
            data = None if payload is None else json.dumps(payload, ensure_ascii=False).encode("utf-8")
            connection.request(method, path, data, {"Content-Type": "application/json"})
            with connection.getresponse() as response:
                return response.status, response.read(MAX_REPLY + 1)
        finally:
            connection.close()

    def warm(self):
        while not self.ready.is_set():
            try:
                status, body = self.request("POST", "/api/generate", {
                    "model": MODEL, "prompt": "", "stream": False, "keep_alive": -1
                }, 30)
                if status == 200 and json.loads(body).get("done") is True:
                    self.ready.set()
                    logging.info("Model ready %s", MODEL)
                    return
            except (OSError, HTTPException, ValueError):
                pass
            time.sleep(2)


def parse_tactics(data, model=MODEL, token_limit=256):
    request = json.loads(data)
    if not isinstance(request, dict) or request.get("model") != model:
        raise ValueError("Invalid model")
    messages = request.get("messages")
    if not isinstance(messages, list) or len(messages) != 2:
        raise ValueError("Invalid messages")
    for role, message in zip(("system", "user"), messages):
        text = message.get("content") if isinstance(message, dict) else None
        if not isinstance(text, str) or not text or message.get("role") != role:
            raise ValueError("Invalid message")
    schema = request.get("format")
    if not isinstance(schema, dict) or schema.get("type") != "object" or not isinstance(schema.get("required"), list):
        raise ValueError("JSON Schema required")
    options = request.get("options")
    tokens = options.get("num_predict") if isinstance(options, dict) else None
    if type(tokens) is not int or not 1 <= tokens <= token_limit:
        raise ValueError("Invalid token budget")
    return {"model": model, "messages": messages, "format": schema, "stream": False,
            "options": {"temperature": 0, "num_predict": tokens, "num_ctx": 2048}, "keep_alive": -1}


class Handler(SimpleHTTPRequestHandler):
    extensions_map = {**SimpleHTTPRequestHandler.extensions_map, ".wasm": "application/wasm"}

    def setup(self):
        super().setup()
        self.connection.settimeout(5)

    def admitted(self):
        if ipaddress.ip_address(self.client_address[0]) in self.server.subnet:
            return True
        self.respond(403, b'{"error":"LAN access only"}')
        return False

    def respond(self, status, body, content_type="application/json", cache="no-store"):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", cache)
        self.end_headers()
        if self.command != "HEAD":
            try:
                self.wfile.write(body)
            except (ConnectionError, TimeoutError):
                pass

    def do_GET(self):
        if self.admitted():
            if self.path == STATUS:
                if self.server.gateway.ready.is_set():
                    self.respond(200, json.dumps({"ready": True, "model": MODEL}).encode("ascii"))
                else:
                    self.respond(503, b'{"ready":false}')
            elif self.path.startswith(CONTENT) and self.server.content is not None:
                self.send_content()
            else:
                super().do_GET()

    def send_content(self):
        try:
            profile, hud = self.server.content.load()
        except (OSError, ValueError, TypeError, KeyError, InvalidSignature) as error:
            logging.warning("Web content unavailable: %s", type(error).__name__)
            self.respond(503, b'{"error":"Content unavailable"}')
            return
        if self.path == CONTENT + "current":
            self.respond(200, json.dumps(profile, ensure_ascii=False).encode("utf-8"))
        elif hud is not None and self.path == CONTENT + "hud/" + profile["hud"]:
            self.respond(200, hud, "image/png", "public, max-age=31536000, immutable")
        else:
            self.respond(404, b'{"error":"Unknown content"}')

    def do_HEAD(self):
        if self.admitted():
            super().do_HEAD()

    def list_directory(self, path):
        self.send_error(404)
        return None

    def guess_type(self, path):
        return super().guess_type(path.removesuffix(".gz"))

    def end_headers(self):
        path = urlsplit(self.path).path
        if path.startswith("/Build/"):
            if path.endswith(".gz"):
                self.send_header("Content-Encoding", "gzip")
            self.send_header("Cache-Control", "public, max-age=31536000, immutable")
        elif path in ("/", "/index.html"):
            self.send_header("Cache-Control", "no-cache")
        super().end_headers()

    def do_POST(self):
        if not self.admitted():
            return
        if self.headers.get("Origin") != f"http://{self.headers.get('Host')}" or self.headers.get("Host") != self.server.host_header:
            self.respond(403, b'{"error":"Same-origin request required"}')
            return
        if self.server.rounds is not None and self.path in (ROUNDS, ROUNDS + "/checkpoint", ROUNDS + "/close"):
            self.save_round()
            return
        if self.path == THINKING_CHAT and self.server.thinking_gateway is not None:
            self.send_thinking()
            return
        if self.path != CHAT:
            self.respond(404, b'{"error":"Unknown route"}')
            return
        started = time.monotonic()
        try:
            size = int(self.headers.get("Content-Length", 0))
            if not 0 < size <= MAX_REQUEST:
                raise ValueError("Invalid body size")
            self.connection.settimeout(INFERENCE_BUDGET)
            payload = parse_tactics(self.rfile.read(size))
        except (ValueError, OSError, RecursionError):
            self.respond(400, b'{"error":"Invalid tactics request"}')
            return
        gateway = self.server.gateway
        if not gateway.ready.is_set() or not gateway.slot.acquire(blocking=False):
            self.respond(503, b'{"error":"Model unavailable or busy"}')
            return
        try:
            remaining = INFERENCE_BUDGET - (time.monotonic() - started)
            if remaining <= 0:
                raise TimeoutError
            status, data = gateway.request("POST", "/api/chat", payload, remaining)
            elapsed = time.monotonic() - started
            if elapsed > INFERENCE_BUDGET:
                raise TimeoutError
            if status != 200 or len(data) > MAX_REPLY:
                self.respond(503, b'{"error":"Model unavailable"}')
                return
            logging.info("Schema completion model=%s elapsed_ms=%d", MODEL, round(elapsed * 1000))
            self.respond(200, data)
        except TimeoutError:
            self.respond(504, b'{"error":"Model deadline"}')
        except (OSError, HTTPException):
            gateway.ready.clear()
            threading.Thread(target=gateway.warm, daemon=True).start()
            self.respond(503, b'{"error":"Model unavailable"}')
        finally:
            gateway.slot.release()

    def send_thinking(self):
        deadline = time.monotonic() + INFERENCE_BUDGET
        try:
            size = int(self.headers.get("Content-Length", 0))
            if not 0 < size <= MAX_REQUEST:
                raise ValueError("Invalid body size")
            self.connection.settimeout(INFERENCE_BUDGET)
            payload = parse_tactics(self.rfile.read(size), THINKING_MODEL, token_limit=384)
            payload["messages"][0]["content"] += "\n" + THINKING_LANGUAGE
            payload.update(think=True, stream=True, keep_alive="2m")
        except (ValueError, OSError, RecursionError):
            self.respond(400, b'{"error":"Invalid tactics request"}')
            return

        gateway = self.server.thinking_gateway
        if not gateway.slot.acquire(blocking=False):
            self.respond(503, b'{"error":"Debug model busy"}')
            return
        sent_headers = False
        upstream = HTTPConnection("127.0.0.1", gateway.port, timeout=INFERENCE_BUDGET)
        try:
            upstream.request("POST", "/api/chat", json.dumps(payload), {"Content-Type": "application/json"})
            with upstream.getresponse() as response:
                if response.status != 200:
                    self.respond(503, b'{"error":"Debug model unavailable"}')
                    return
                self.send_response(200)
                self.send_header("Content-Type", "application/x-ndjson")
                self.send_header("Cache-Control", "no-store")
                self.send_header("Connection", "close")
                self.end_headers()
                self.close_connection = sent_headers = True
                total = 0
                while True:
                    remaining = deadline - time.monotonic()
                    if remaining <= 0:
                        raise TimeoutError
                    if upstream.sock is not None:
                        upstream.sock.settimeout(remaining)
                    line = response.readline(8193)
                    if time.monotonic() >= deadline:
                        raise TimeoutError
                    if not line:
                        return
                    total += len(line)
                    if len(line) > 8192 or total > 98304:
                        raise ValueError("Thinking stream too large")
                    self.wfile.write(line)
                    self.wfile.flush()
        except (OSError, HTTPException, ValueError) as error:
            if not sent_headers:
                self.respond(504 if isinstance(error, TimeoutError) else 503, b'{"error":"Debug stream unavailable"}')
            else:
                try:
                    self.wfile.write(b'{"error":"Timeout"}\n' if isinstance(error, TimeoutError) else
                                     b'{"error":"Debug stream unavailable"}\n')
                except OSError:
                    pass
        finally:
            upstream.close()
            gateway.slot.release()

    def save_round(self):
        closing = self.path.endswith("/close")
        try:
            size = int(self.headers.get("Content-Length", 0))
            if not 0 < size <= (1024 if closing else MAX_BODY):
                self.respond(413, b'{"error":"Invalid record size"}')
                return
            body = self.rfile.read(size)
            if len(body) != size:
                raise ValueError("incomplete recording")
            if closing:
                self.server.rounds.close(body)
            else:
                self.server.rounds.store(body, final=self.path == ROUNDS)
        except RoundConflict:
            self.respond(409, b'{"error":"Round conflict"}')
            return
        except (ValueError, OSError, RecursionError):
            self.respond(422, b'{"error":"Invalid round record"}')
            return
        except sqlite3.Error:
            self.respond(503, b'{"error":"Temporarily unavailable"}')
            return
        self.respond(200, b'{"stored":true}')


def recover_rounds(rounds):
    while True:
        try:
            rounds.expire()
        except sqlite3.Error:
            logging.warning("Web checkpoint recovery temporarily unavailable")
        time.sleep(5)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", required=True, type=Path)
    parser.add_argument("--host", required=True, type=ipaddress.IPv4Address)
    parser.add_argument("--subnet", required=True, type=ipaddress.IPv4Network)
    parser.add_argument("--port", type=int, default=8770)
    parser.add_argument("--ollama-port", type=int, default=11701)
    parser.add_argument("--thinking-ollama-port", type=int)
    parser.add_argument("--content-root", type=Path)
    parser.add_argument("--content-key", type=Path)
    parser.add_argument("--telemetry-db", type=Path)
    args = parser.parse_args()
    if args.host not in args.subnet or not args.host.is_private or not args.subnet.is_private:
        parser.error("Bind a host in the specified private subnet")
    if args.thinking_ollama_port is not None and (
            not args.host.is_loopback or not 1024 <= args.thinking_ollama_port <= 65535 or
            args.thinking_ollama_port in (args.port, args.ollama_port)):
        parser.error("Thinking debug requires a loopback host and a separate Ollama port")
    if not (args.root / "index.html").is_file():
        parser.error("The Web build root must contain index.html")
    if (args.content_root is None) != (args.content_key is None):
        parser.error("Web content requires a root and a signature verification key")

    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(message)s")
    handler = functools.partial(Handler, directory=str(args.root.resolve()))
    with ThreadingHTTPServer((str(args.host), args.port), handler) as server:
        server.subnet = args.subnet
        server.host_header = f"{args.host}:{args.port}"
        server.gateway = Gateway(args.ollama_port)
        server.thinking_gateway = Gateway(args.thinking_ollama_port) if args.thinking_ollama_port else None
        server.content = WebContent(args.content_root, args.content_key) if args.content_root else None
        server.rounds = WebRounds(args.telemetry_db) if args.telemetry_db else None
        if server.rounds is not None:
            threading.Thread(target=recover_rounds, args=(server.rounds,), daemon=True).start()
        threading.Thread(target=server.gateway.warm, daemon=True).start()
        logging.info("Web listening on http://%s", server.host_header)
        server.serve_forever()


if __name__ == "__main__":
    main()
