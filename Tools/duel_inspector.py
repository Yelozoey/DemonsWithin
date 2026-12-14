"""Build a self-contained local inspector from manual .trace files and legacy single-player logs."""
import argparse
import json
import math
from pathlib import Path


def prepare(source, title):
    raw = source.get("record", source)
    if not isinstance(raw.get("step"), int) or not 0 < raw["step"] <= 2_000_000 or "opportunities" not in raw:
        raise ValueError("Expected a single-player duel record")
    keys = ("step", "fixedStepSeconds", "modeAtExport", "rulesVersion", "input", "strikes",
            "opportunities", "llm", "opponentBehaviors", "hasOpenOpportunity", "openOpportunity",
            "droppedInput", "droppedOpportunities", "droppedStrikes", "droppedOpponentBehaviors")
    record = {k: raw[k] for k in keys if k in raw}
    frames = source.get("frames", [])
    dropped = source.get("dropped", 0)
    if frames:
        if source.get("version") != 1 or dropped < 0 or len(frames) + dropped != raw["step"]:
            raise ValueError("Trace length or version mismatch")
        for i, f in enumerate(frames, dropped + 1):
            if (f["step"] != i or not math.isfinite(f["time"]) or
                    len(f["nodes"]) != len(f["states"]) or not -1 <= f["active"] < len(f["nodes"])):
                raise ValueError(f"Invalid frame at {i}")
    return dict(title=title, record=record, frames=frames, dropped=dropped, version=1)


def verify(folder):
    samples = sorted(folder.glob("*.trace"))
    if not samples:
        raise ValueError("No traces in suite")
    for path in samples:
        def read(ext):
            return json.loads(path.with_suffix(ext).read_text(encoding="utf-8-sig"))
        baseline, live = read(".control"), read(".json")
        for record in (baseline, live):
            record.pop("matchId")
        if baseline != live:
            raise ValueError(f"Trace changed the event stream for {path}")
        trace = prepare(read(".trace"), path.stem)
        for name in ("opportunities", "strikes", "opponentBehaviors", "input"):
            if live[name] != trace["record"][name]:
                raise ValueError(f"Inconsistent {name} in {path}")
        frames = trace["frames"]
        if not frames or trace["dropped"]:
            raise ValueError("Missing frame history")
        for f, g in zip(frames, frames[1:]):
            if any(f["after" + who.title()]["hp"] != g[who]["hp"] for who in ("player", "demon")):
                raise ValueError(f"HP discontinuity at {g['step']}")
        print(path.name, len(frames), "steps verified")


def build(records):
    payload = json.dumps(records, ensure_ascii=False, separators=(",", ":"), allow_nan=False)
    template = Path(__file__).with_suffix(".html").read_text(encoding="utf-8")
    return template.replace("/*DATA*/[]", payload.replace("<", "\\u003c"))


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("inputs", type=Path, nargs="*")
    cli.add_argument("--verify", type=Path)
    cli.add_argument("--out", type=Path)
    args = cli.parse_args()
    if args.verify:
        verify(args.verify)
    if args.out:
        with args.out.open("x", encoding="utf-8") as out:
            out.write(build([prepare(json.loads(p.read_text(encoding="utf-8-sig")), p.stem)
                             for p in args.inputs]))
    elif args.inputs or not args.verify:
        cli.error("Specify --out when building an inspector")
