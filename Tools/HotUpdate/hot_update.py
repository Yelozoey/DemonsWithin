"""Publish and serve signed Windows playtest updates."""

import argparse
import base64
import hashlib
import ipaddress
import json
import re
import shutil
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from uuid import uuid4


VERSION = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]{0,47}\Z")
OBJECT_PATH = re.compile(r"/objects/([0-9a-f]{64})\Z")
BLOCK = 1024 * 1024
MAX_MANIFEST = 4 * BLOCK
MAX_FILE = 1024 * BLOCK
BASE_FORMAT = "win64-1"
TACTICS_CONFIG_LIMIT = 16 * 1024
TACTICS_SCRIPT_LIMIT = 64 * 1024
COMBAT_RANGES = {
    "damageMultiplier": (0.1, 5), "maxPosture": (1, 1000),
    "postureRecoveryPerSecond": (1, 500), "postureRecoveryDelaySeconds": (0.1, 10),
    "postureBreakSeconds": (0.1, 5), "groundComboWindowScale": (0.5, 2),
    "airOpenerWindowSeconds": (0.1, 3), "airFollowupWindowSeconds": (0.1, 2),
}


def json_bytes(value):
    return json.dumps(value, ensure_ascii=True, separators=(",", ":")).encode("ascii")


def encode(value):
    return base64.b64encode(value).decode("ascii")


def atomic_write(path, data):
    scratch = path.with_name(f".{path.name}.{uuid4().hex}.tmp")
    try:
        scratch.write_bytes(data)
        scratch.replace(path)
    finally:
        scratch.unlink(missing_ok=True)


def keygen(args):
    from cryptography.hazmat.primitives import serialization
    from cryptography.hazmat.primitives.asymmetric import rsa

    args.private.parent.mkdir(parents=True, exist_ok=True)
    args.public.parent.mkdir(parents=True, exist_ok=True)
    key = rsa.generate_private_key(public_exponent=65537, key_size=3072)
    with args.private.open("xb") as stream:
        stream.write(key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8,
                                       serialization.NoEncryption()))
    numbers = key.public_key().public_numbers()
    atomic_write(args.public, json_bytes({
        "modulus": encode(numbers.n.to_bytes(384, "big")),
        "exponent": encode(numbers.e.to_bytes(3, "big")),
    }))
    print("Public key:", args.public)


def object_entry(path, name, objects):
    size = path.stat().st_size
    if not 0 < size <= MAX_FILE:
        raise ValueError(f"Invalid file size: {path}")
    with path.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    destination = objects / digest
    if destination.exists():
        with destination.open("rb") as stream:
            if hashlib.file_digest(stream, "sha256").hexdigest() != digest:
                raise ValueError(f"Existing object is corrupt: {digest}")
    else:
        scratch = objects / (digest + "." + uuid4().hex + ".tmp")
        try:
            shutil.copyfile(path, scratch)
            with scratch.open("rb") as stream:
                if hashlib.file_digest(stream, "sha256").hexdigest() != digest:
                    raise ValueError(f"Input changed during publication: {path}")
            scratch.replace(destination)
        finally:
            scratch.unlink(missing_ok=True)
    return {"name": name, "size": size, "sha256": digest}


def publish(args):
    from cryptography.hazmat.primitives import hashes, serialization
    from cryptography.hazmat.primitives.asymmetric import padding

    key = serialization.load_pem_private_key(args.key.read_bytes(), password=None)
    objects = args.root / "objects"
    channel = args.root / "channel"
    objects.mkdir(parents=True, exist_ok=True)
    channel.mkdir(parents=True, exist_ok=True)
    current = channel / "current.json"
    if current.exists():
        envelope = json.loads(current.read_bytes())
        previous = base64.b64decode(envelope["payload"], validate=True)
        key.public_key().verify(base64.b64decode(envelope["signature"], validate=True),
                                previous, padding.PKCS1v15(), hashes.SHA256())
        if args.sequence <= json.loads(previous)["sequence"]:
            raise ValueError("Sequence must increase for every publication.")

    names = {f"DuelLive_{args.assets}.bytes", f"DuelLive_{args.assets}.hash",
             "DuelLive.version", "BuiltinCatalog.bytes"}
    candidates = sorted(path for path in args.package.iterdir()
                        if path.is_file() and (path.name in names or path.suffix == ".bundle"))
    if not names.issubset({path.name for path in candidates}) or not any(p.suffix == ".bundle" for p in candidates):
        raise ValueError(f"Missing YooAsset runtime files for DuelLive {args.assets}.")
    entries = []
    if args.dll is not None:
        entries.append(object_entry(args.dll, "DemonsWithin.Live.dll", objects))
    if args.config is not None:
        if not 0 < args.config.stat().st_size <= TACTICS_CONFIG_LIMIT:
            raise ValueError("Tactics configuration exceeds the client limit.")
        config = json.loads(args.config.read_text(encoding="utf-8-sig"))
        if not isinstance(config, dict) or config.get("schema") != 1:
            raise ValueError("Tactics configuration requires schema 1.")
        if "commentaryMode" in config and (config["commentaryMode"] != "analysis" or config.get("commentarySchema") != 1):
            raise ValueError("Analysis commentary requires commentaryMode analysis and commentarySchema 1.")
        if "commentaryLines" in config or "commentarySchema" in config:
            if type(config.get("commentarySchema")) is not int or config["commentarySchema"] != 1:
                raise ValueError("Demon commentary requires commentarySchema 1.")
            commentary = config.get("commentaryLines")
            if not isinstance(commentary, dict):
                raise ValueError("Demon commentary requires an object.")
            for cue in ("observe", "pressure", "retreat", "guard", "dodge"):
                lines = commentary.get(cue)
                if (not isinstance(lines, list) or not 2 <= len(lines) <= 8 or
                        any(not isinstance(line, str) or not line.strip() or
                            "\r" in line or "\n" in line or len(line.encode("utf-16-le")) > 40 for line in lines) or
                        len({line.strip() for line in lines}) != len(lines)):
                    raise ValueError(f"Invalid demon commentary for {cue}.")
        if "ui" in config or "uiSchema" in config:
            if type(config.get("uiSchema")) is not int or config["uiSchema"] != 1:
                raise ValueError("UI configuration requires uiSchema 1.")
            ui = config.get("ui")
            if not isinstance(ui, dict):
                raise ValueError("UI configuration requires an object.")
            scale = ui.get("fontScale", 1)
            if type(scale) not in (int, float) or not (scale == 0 or .8 <= scale <= 1.3):
                raise ValueError("Invalid UI font scale.")
            for kind in ("texts", "colors", "panels"):
                ui_entries = ui.get(kind, [])
                if not isinstance(ui_entries, list):
                    raise ValueError(f"Invalid UI {kind}.")
                seen = set()
                for item in ui_entries:
                    entry_key = item.get("key") if isinstance(item, dict) else None
                    if not isinstance(entry_key, str) or not re.fullmatch(r"[a-z0-9._]{1,48}", entry_key) or entry_key in seen:
                        raise ValueError(f"Invalid or duplicate key in UI {kind}.")
                    seen.add(entry_key)
                    if kind == "panels":
                        for field, low, high in (("offsetX", -1000, 1000), ("offsetY", -1000, 1000),
                                                 ("width", 0, 1920), ("height", 0, 1080)):
                            number = item.get(field, 0)
                            if type(number) not in (int, float) or not low <= number <= high:
                                raise ValueError(f"Invalid UI panel {entry_key} {field}.")
                        if type(item.get("hidden", False)) is not bool:
                            raise ValueError(f"Invalid UI panel {entry_key} visibility.")
                        continue
                    value = item.get("value")
                    if (not isinstance(value, str) or (kind == "texts" and
                            (len(value.encode("utf-16-le")) > 320 or "\r" in value or "\n" in value)) or
                            (kind == "colors" and not re.fullmatch(r"#[a-fA-F0-9]{6}(?:[a-fA-F0-9]{2})?", value))):
                        raise ValueError(f"Invalid UI {kind} value for {entry_key}.")
        if "combat" in config or "combatSchema" in config:
            if type(config.get("combatSchema")) is not int or config["combatSchema"] != 1:
                raise ValueError("Combat rules require combatSchema 1.")
            combat = config["combat"]
            if not isinstance(combat, dict):
                raise ValueError("Combat rules require an object.")
            health = combat.get("maxHealth")
            if type(health) is not int or not 1 <= health <= 10000:
                raise ValueError("Combat maxHealth must be an integer from 1 to 10000.")
            for field, (low, high) in COMBAT_RANGES.items():
                value = combat.get(field)
                if type(value) not in (int, float) or not low <= value <= high:
                    raise ValueError(f"Combat {field} must be from {low} to {high}.")
            if "playerDamageMultiplier" in combat:
                value = combat["playerDamageMultiplier"]
                if type(value) not in (int, float) or not 0.1 <= value <= 5:
                    raise ValueError("Combat playerDamageMultiplier must be from 0.1 to 5.")
        entries.append(object_entry(args.config, "DuelLive.Tactics.json", objects))
    if args.lua is not None:
        if not 0 < args.lua.stat().st_size <= TACTICS_SCRIPT_LIMIT:
            raise ValueError("Tactics script exceeds the client limit.")
        args.lua.read_text(encoding="utf-8-sig")
        entries.append(object_entry(args.lua, "DuelLive.Tactics.lua", objects))
    for path in candidates:
        if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,119}", path.name):
            raise ValueError(f"Unsupported YooAsset filename: {path.name}")
        entries.append(object_entry(path, path.name, objects))
    payload = json_bytes({"schema": 1, "baseFormat": BASE_FORMAT, "sequence": args.sequence,
                          "version": args.version, "assetVersion": args.assets, "files": entries})
    signed = json_bytes({"payload": encode(payload), "signature": encode(
        key.sign(payload, padding.PKCS1v15(), hashes.SHA256()))})
    if len(signed) > MAX_MANIFEST:
        raise ValueError("Signed manifest exceeds the client size limit.")
    atomic_write(current, signed)
    print(f"Published {args.version}: {len(entries)} files, {sum(entry['size'] for entry in entries)} bytes")


class Reader(BaseHTTPRequestHandler):
    def setup(self):
        super().setup()
        self.connection.settimeout(12)

    def do_GET(self):
        if self.server.subnet and ipaddress.ip_address(self.client_address[0]) not in self.server.subnet:
            self.send_error(403)
            return
        if self.path == "/health":
            self.reply(b'{"ok":true}', "application/json")
            return
        if self.path == "/channel/current.json":
            path = self.server.root / "channel/current.json"
            if path.is_file():
                self.reply(path.read_bytes(), "application/json")
                return
        match = OBJECT_PATH.fullmatch(self.path)
        if match:
            path = self.server.root / "objects" / match[1]
            if path.is_file():
                with path.open("rb") as stream:
                    self.send_response(200)
                    self.send_header("Content-Type", "application/octet-stream")
                    self.send_header("Content-Length", str(path.stat().st_size))
                    self.send_header("Cache-Control", "public, max-age=31536000, immutable")
                    self.send_header("X-Content-Type-Options", "nosniff")
                    self.end_headers()
                    try:
                        shutil.copyfileobj(stream, self.wfile, BLOCK)
                    except (BrokenPipeError, ConnectionResetError, TimeoutError):
                        pass
                return
        self.send_error(404)

    def reply(self, body, media_type):
        self.send_response(200)
        self.send_header("Content-Type", media_type)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, format, *args):
        print(f"{self.log_date_time_string()} {format % args}", flush=True)


def serve(args):
    if not args.host.is_loopback and (args.subnet is None or args.host not in args.subnet):
        raise ValueError("A LAN listener requires an allowlisted subnet covering its address.")
    root = args.root.resolve(strict=True)
    with ThreadingHTTPServer((str(args.host), args.port), Reader) as server:
        server.root = root
        server.subnet = args.subnet
        print(f"Update server listening on {args.host}:{server.server_port}", flush=True)
        server.serve_forever()


def version(value):
    if not VERSION.fullmatch(value) or value.endswith("."):
        raise argparse.ArgumentTypeError("Invalid release identifier.")
    return value


def sequence(value):
    number = int(value)
    if not 0 < number < 2**31:
        raise argparse.ArgumentTypeError("Sequence must fit a positive 32-bit integer.")
    return number


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    actions = parser.add_subparsers(dest="action", required=True)
    keys = actions.add_parser("keygen")
    keys.add_argument("--private", required=True, type=Path)
    keys.add_argument("--public", required=True, type=Path)
    release = actions.add_parser("publish")
    release.add_argument("--root", required=True, type=Path)
    release.add_argument("--key", required=True, type=Path)
    release.add_argument("--dll", type=Path, help="optional Mono-only code payload")
    release.add_argument("--config", type=Path, help="optional duel tactics configuration")
    release.add_argument("--lua", type=Path, help="optional duel tactics ranking script")
    release.add_argument("--package", required=True, type=Path)
    release.add_argument("--version", required=True, type=version)
    release.add_argument("--assets", required=True, type=version)
    release.add_argument("--sequence", required=True, type=sequence)
    listener = actions.add_parser("serve")
    listener.add_argument("--root", required=True, type=Path)
    listener.add_argument("--host", type=ipaddress.IPv4Address, default=ipaddress.IPv4Address("127.0.0.1"))
    listener.add_argument("--port", type=int, default=8767)
    listener.add_argument("--subnet", type=ipaddress.IPv4Network)
    args = parser.parse_args()
    {"keygen": keygen, "publish": publish, "serve": serve}[args.action](args)


if __name__ == "__main__":
    main()
