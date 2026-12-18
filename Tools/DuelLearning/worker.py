"""Offline evaluation of actual model output, or training features with the separate capture binary."""
from pathlib import Path
import argparse
import csv
from hashlib import sha256
import json
import random
import subprocess
import time

from corpus import digest


def load(path):
    manifest = json.loads(path.with_name("split.json").read_text("utf8"))
    if digest(path) != manifest[path.stem]["sha256"]:
        raise ValueError("split changed")
    return [json.loads(line) for line in path.read_text(encoding="utf8").splitlines()]


def run(args):
    source = args.dataset
    extractor = args.capture
    if extractor and (source.stem not in ("train", "dev") or args.adapter or args.shuffle or args.limit):
        raise ValueError("only training/development data can enter the extractor")
    target = args.output
    if target.exists():
        raise FileExistsError(target)
    target.parent.mkdir(exist_ok=True, parents=True)
    rows = load(source)
    rng = random.Random(args.seed)
    if args.shuffle:
        rng.shuffle(rows)
    if args.limit:
        rows = rows[:args.limit]
    path = args.bin / ("DuelFeatureCapture.exe" if extractor else "DuelInference.exe")
    command = [path, args.lib, args.model, args.device]
    if args.adapter:
        command.append(args.adapter)
    if extractor:
        command.append(target.with_suffix(".bin"))
    started = time.perf_counter()
    with target.with_suffix(".log").open("wb") as logs, subprocess.Popen(
            command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=logs,
            creationflags=subprocess.CREATE_NO_WINDOW) as worker, target.open("x", encoding="utf-8-sig", newline="") as output:
        hello = worker.stdout.readline().decode().strip()
        if not hello.startswith("DW1\t"):
            raise RuntimeError("handshake failed " + hello)
        print(hello, flush=True)
        writer = csv.writer(output)
        writer.writerow("id source kind focus target answer match ms promptMs generationMs inputs outputs reuse".split())
        correct = 0
        warmup = [] if extractor else [dict(id=0, instruction="你是心魔。", facts="对手后退。" if i else "对手架防。",
            choices=["持续架防，延迟击", "后撤拉开，跟进"], target="") for i in range(2)]
        for step, row in enumerate(warmup + rows):
            choices = list(row["choices"])
            if extractor:
                choices.remove(row["target"])
                choices.insert(0, row["target"])
            elif args.shuffle:
                rng.shuffle(choices)
            parts = [str(row["id"]), row["instruction"], row["facts"], *choices]
            assert not any(any(c in x for c in "\n\r\t") for x in parts)
            call = ("\t".join(parts) + "\n").encode()
            t = time.perf_counter_ns()
            worker.stdin.write(call)
            worker.stdin.flush()
            raw = worker.stdout.readline().decode().strip().split("\t")
            duration = (time.perf_counter_ns()-t) / 1e6
            if len(raw) != 8 or raw[:2] != [parts[0], "stop"]:
                raise RuntimeError((row["id"], raw))
            choice = json.loads(raw[7])
            if choice not in choices:
                raise ValueError("invalid model answer")
            if row["id"] == 0:
                continue
            match = int(choice == row["target"])
            if extractor and not match:
                raise RuntimeError("training path diverged")
            correct += match
            writer.writerow([row[k] for k in ("id", "source", "kind", "focus", "target")] +
                            [choice, match, round(duration, 2), raw[5], raw[6], raw[2], raw[3], raw[4]])
            if (step+1) % 100 == 0:
                output.flush()
                print(step+1, round(time.perf_counter()-started, 1), flush=True)
        worker.stdin.close()
        if worker.wait(timeout=30):
            raise RuntimeError("worker stopped")
    print("features" if extractor else "matches", correct, len(rows), round(time.perf_counter()-started, 1), flush=True)
    metadata = dict(handshake=hello, worker=digest(path), split=digest(source), model=digest(args.model),
                    adapter=digest(args.adapter) if args.adapter else None, capture=extractor,
                    rows=len(rows), seed=args.seed, shuffled=args.shuffle)
    if extractor:
        metadata["features"] = digest(target.with_suffix(".bin"))
    target.with_suffix(".json").write_text(json.dumps(metadata, indent=2), "utf8")


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    for name in ("bin", "lib", "model", "dataset", "output"):
        ap.add_argument(name, type=Path)
    ap.add_argument("--adapter", type=Path)
    ap.add_argument("--capture", action="store_true")
    ap.add_argument("--shuffle", action="store_true")
    ap.add_argument("--device", choices=["gpu", "cpu"], default="gpu")
    ap.add_argument("--seed", type=int, default=1216)
    ap.add_argument("--limit", type=int)
    run(ap.parse_args())

