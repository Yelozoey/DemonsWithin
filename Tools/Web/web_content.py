"""Publish an independent signed Web rules and HUD channel."""

import argparse
import base64
import json
from pathlib import Path
import re
import struct
import sys
import threading

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import padding, rsa

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "HotUpdate"))
from hot_update import atomic_write, encode, json_bytes, object_entry

from hashlib import sha256


NAME = re.compile(r"[a-zA-Z0-9_-]{1,64}")
DIGEST = re.compile(r"[a-f0-9]{64}")
LIMITS = {"profile": 16384, "lua": 65536, "hud": 4 * 1024 * 1024}


def key_from_json(path):
    data = json.loads(path.read_bytes())
    number = lambda field: int.from_bytes(base64.b64decode(data[field], validate=True), "big")
    return rsa.RSAPublicNumbers(number("exponent"), number("modulus")).public_key()


def read_manifest(data, key):
    envelope = json.loads(data)
    payload = base64.b64decode(envelope["payload"], validate=True)
    key.verify(base64.b64decode(envelope["signature"], validate=True), payload, padding.PKCS1v15(), hashes.SHA256())
    release = json.loads(payload)
    files = release["files"]
    if (release.get("baseFormat") != "web-1" or release.get("schema") != 1 or
            type(release.get("sequence")) is not int or not 0 < release["sequence"] < 2**31 or
            not NAME.fullmatch(release["version"]) or not isinstance(files, dict) or
            "profile" not in files or not files.keys() <= LIMITS.keys()):
        raise ValueError("invalid Web release")
    for name, entry in files.items():
        if not DIGEST.fullmatch(entry["sha256"]) or type(entry["size"]) is not int or not 0 < entry["size"] <= LIMITS[name]:
            raise ValueError("invalid Web object")
    return release


def validate_profile(data):
    profile = json.loads(data)
    if not isinstance(profile, dict) or any(profile.get(key) != 1 for key in ("schema", "combatSchema", "uiSchema")):
        raise ValueError("Web config requires tactics, combat and HUD schema 1")
    if not isinstance(profile.get("combat"), dict) or not isinstance(profile.get("ui"), dict):
        raise ValueError("Missing combat or HUD values")


def validate_hud(data):
    if (data[:16] != b"\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR" or
            data[16:24] != struct.pack(">II", 1024, 1024)):
        raise ValueError("HUD atlas must be a 1024 by 1024 PNG")


class WebContent:
    def __init__(self, root, public_key):
        self.root, self.key = root, key_from_json(public_key)
        self.current = root / "current.json"
        self.last = None
        self.lock = threading.Lock()

    def load(self):
        with self.lock:
            return self.read_current()

    def read_current(self):
        stamp = self.current.stat().st_mtime_ns
        if self.last is not None and self.last[0] == stamp:
            return self.last[1:]
        release = read_manifest(self.current.read_bytes(), self.key)
        if self.last is not None and release["sequence"] < self.last[1]["sequence"]:
            raise ValueError("Web release sequence went backwards")
        profile = {key: release[key] for key in ("schema", "sequence", "version")}
        hud = None
        for name, entry in release["files"].items():
            path = self.root / "objects" / entry["sha256"]
            with path.open("rb") as file:
                data = file.read(LIMITS[name] + 1)
            if len(data) != entry["size"] or sha256(data).hexdigest() != entry["sha256"]:
                raise ValueError("Web asset hash mismatch")
            if name == "hud":
                validate_hud(data)
                profile["hud"], hud = entry["sha256"], data
            else:
                if name == "profile":
                    validate_profile(data)
                profile[name] = data.decode("utf-8-sig")
        self.last = (stamp, profile, hud)
        return profile, hud


def publish(args):
    key = serialization.load_pem_private_key(args.key.read_bytes(), password=None)
    current = args.root / "current.json"
    if current.exists() and args.sequence <= read_manifest(current.read_bytes(), key.public_key())["sequence"]:
        raise ValueError("Web publication must use an increasing sequence")
    if not NAME.fullmatch(args.version) or not 0 < args.sequence < 2**31:
        raise ValueError("Invalid Web version")
    objects = args.root / "objects"
    objects.mkdir(parents=True, exist_ok=True)
    files = {}
    for name in LIMITS:
        path = getattr(args, name)
        if path is None:
            continue
        if not 0 < path.stat().st_size <= LIMITS[name]:
            raise ValueError(f"Web {name} exceeds limit")
        if name == "hud":
            validate_hud(path.read_bytes())
        elif name == "profile":
            validate_profile(path.read_bytes())
        files[name] = object_entry(path, name, objects)
    payload = json_bytes({"schema": 1, "baseFormat": "web-1", "sequence": args.sequence,
                          "version": args.version, "files": files})
    envelope = {"payload": encode(payload), "signature": encode(key.sign(payload, padding.PKCS1v15(), hashes.SHA256()))}
    atomic_write(current, json_bytes(envelope))
    print(f"Published Web {args.version} ({args.sequence})")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for field in ("root", "key", "profile"):
        parser.add_argument(f"--{field}", required=True, type=Path)
    for field in ("lua", "hud"):
        parser.add_argument(f"--{field}", type=Path)
    parser.add_argument("--version", required=True)
    parser.add_argument("--sequence", required=True, type=int)
    publish(parser.parse_args())
