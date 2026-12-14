"""Restore locally licensed Unity packages with their original asset GUIDs."""

import argparse
import gzip
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import shutil
import tarfile
import tempfile


PROJECT = Path(__file__).resolve().parents[1]
PACKAGES = {
    "Lucy 1.0.unitypackage": (
        "Assets/Lucy",
        "2bf967cfd170186ca3ba0d60f5b80b4f7411fd8c45a8a2832a158d4bba05e0e4",
    ),
    "Animancer Pro v8 8.4.0.unitypackage": (
        "Packages/com.kybernetik.animancer",
        "32c6b89a60873644b46d6f257ba6bb5d2901a76f8502fd3fba8c672c4a49f6a3",
    ),
}
AVATAR_DIRECTORY = PROJECT / "Assets/DemonsWithin/Resources/DuelAvatars"
AVATARS = ("AvatarSample_M.vrm", "AvatarSample_B.vrm")


def file_digest(path):
    with path.open("rb") as file:
        return hashlib.file_digest(file, "sha256").hexdigest()


def find_input(name, directories, digest=None):
    candidates = (directory / name for directory in directories if directory.is_dir())
    for candidate in candidates:
        if candidate.is_file() and (digest is None or file_digest(candidate) == digest):
            return candidate
    return None


def within(path, directory):
    if not path.resolve().is_relative_to(directory.resolve()):
        raise ValueError(f"Path leaves its permitted directory: {path}")
    return path


def extract_package(package, prefix, scratch):
    entries = {}
    # Unity packages may have gzip extra fields. Let gzip decode the header
    # before streaming tar entries (tarfile's r|gz parser fails on some Python versions).
    with gzip.open(package, "rb") as stream, tarfile.open(fileobj=stream, mode="r|") as archive:
        for member in archive:
            key, _, field = member.name.rpartition("/")
            if not member.isfile() or field not in {"pathname", "asset", "asset.meta"}:
                continue
            if not re.fullmatch(r"[0-9a-fA-F]{32}", key):
                raise ValueError(f"Invalid package entry: {member.name}")
            group = entries.setdefault(key, {})
            with archive.extractfile(member) as source:
                if field == "pathname":
                    group[field] = source.read().decode("utf-8-sig").splitlines()[0]
                else:
                    output = scratch / f"{key}-{field}"
                    with output.open("xb") as destination:
                        shutil.copyfileobj(source, destination)
                    group[field] = output

    destinations = {}
    for group in entries.values():
        path = PurePosixPath(group["pathname"])
        if not path.is_relative_to(prefix) or ".." in path.parts or "\\" in str(path):
            raise ValueError(f"Unexpected package path: {path}")
        for field, suffix in (("asset", ""), ("asset.meta", ".meta")):
            if field in group:
                relative = str(path) + suffix
                within(PROJECT / relative, PROJECT)
                if relative in destinations:
                    raise ValueError(f"Duplicate package path: {relative}")
                destinations[relative] = group[field]
    return destinations


def normalized(data):
    return data.replace(b"\r\n", b"\n")


def patched_metadata(original, patch):
    source = normalized(original.read_bytes())
    if hashlib.sha256(source).hexdigest() != patch["source"]:
        raise ValueError(f"Unexpected original metadata: {original.name}")
    lines = source.decode("utf-8").splitlines(keepends=True)
    for start, end, replacement in reversed(patch["edits"]):
        lines[start:end] = [replacement]
    result = "".join(lines).encode("utf-8")
    if hashlib.sha256(result).hexdigest() != patch["result"]:
        raise ValueError(f"Unable to restore metadata: {original.name}")
    return result


def publish_assets(staged, patches):
    writes = []
    preserved = []
    for relative, source in staged.items():
        destination = PROJECT / relative
        patch = patches.get(relative)
        if patch is None:
            if not destination.exists():
                writes.append((destination, source, None))
            continue

        result = patched_metadata(source, patch)
        if destination.exists():
            current = normalized(destination.read_bytes())
            if current == result:
                continue
            if hashlib.sha256(current).hexdigest() != patch["source"]:
                preserved.append(relative)
                continue
        writes.append((destination, None, result))

    for destination, source, data in writes:
        destination.parent.mkdir(parents=True, exist_ok=True)
        if source is not None:
            with destination.open("xb") as target, source.open("rb") as original:
                shutil.copyfileobj(original, target)
        else:
            with tempfile.NamedTemporaryFile(dir=destination.parent, delete=False) as target:
                target.write(data)
            Path(target.name).replace(destination)

    print(f"Unity packages: {len(staged)} entries checked, {len(writes)} files restored.")
    for relative in preserved:
        print(f"Kept locally modified importer settings: {relative}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--assets-directory", type=Path, action="append", default=[])
    options = parser.parse_args()
    directories = options.assets_directory + [Path.home() / "Downloads"]

    inputs = {}
    missing = []
    for name, (prefix, digest) in PACKAGES.items():
        package = find_input(name, directories, digest)
        if package is None:
            missing.append(f"{name} (original archive SHA-256: {digest})")
        else:
            inputs[package] = prefix

    avatars = {}
    for name in AVATARS:
        destination = within(AVATAR_DIRECTORY / name, PROJECT)
        if destination.is_file():
            continue
        source = find_input(name, directories)
        if source is None:
            missing.append(name)
        else:
            with source.open("rb") as avatar:
                if avatar.read(4) != b"glTF":
                    raise SystemExit(f"Not a binary VRM file: {source}")
            avatars[destination] = source

    if missing:
        raise SystemExit("Place the following licensed files in Downloads or specify "
                         "--assets-directory:\n  " + "\n  ".join(missing))

    patches = json.loads(Path(__file__).with_name("DevelopmentAssetImportSettings.json")
                         .read_text(encoding="utf-8"))
    with tempfile.TemporaryDirectory(prefix="demons-unity-assets-") as temp:
        staged = {}
        for package, prefix in inputs.items():
            scratch = Path(temp) / package.stem
            scratch.mkdir()
            staged.update(extract_package(package, prefix, scratch))
        if not patches.keys() <= staged.keys():
            raise SystemExit("The Lucy importer settings do not match the package contents.")
        publish_assets(staged, patches)

    for destination, source in avatars.items():
        with destination.open("xb") as target, source.open("rb") as original:
            shutil.copyfileobj(original, target)
    print(f"VRM character assets: {len(AVATARS)} available.")


if __name__ == "__main__":
    main()
