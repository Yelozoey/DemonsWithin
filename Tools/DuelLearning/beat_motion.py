"""Compare actual displayed clips with the brief pause before imitating a pair."""
import argparse
import csv
import json
from itertools import groupby
from pathlib import Path


def timeline(frames, motor):
    demon = [r for r in motor if r["who"] == "1"]
    if len(demon) != len(frames) or not frames:
        raise ValueError("Incomplete render recording")
    out = []
    for frame, track in zip(frames, demon):
        step = int(frame["step"])
        if frame["t"] != track["t"] or (out and out[-1][0] > step):
            raise ValueError("Misaligned motion and combat recordings")
        out.append((step, frame["demonPhase"], track["clip"]))
    return out


def starts(clip):
    return ("Walk" in clip or "Run" in clip) and "_Start" in clip


def inspect(tag, moves, frames):
    for row in moves:
        start, end = row.get("pairWaitFrom", 0), row.get("pairWaitLast", 0)
        if not start:
            continue
        if start > end:
            raise ValueError("Reversed wait interval")
        previous = [v for v in frames if v[0] < start]
        during = [v for v in frames if start <= v[0] <= end]
        after = next((v for v in frames if v[0] > end), None)
        clips = [v[2] for v in during]
        before = previous[-1][2] if previous else None
        changed = [v for v, _ in groupby([before] + clips)]
        new_starts = sum(starts(v) for v in changed[1:]) if before and clips else None
        follow = next((r["step"] for r in moves if r["player"] and r["attack"]
                       and r["segment"] == 2 and r["openingNumber"] == row["openingNumber"]
                       and r["step"] > row["step"]), None)
        yield dict(round=tag, move=row["id"], first=row["step"], second=follow,
                   waitBegin=start, waitEnd=end, rendered=len(clips),
                   previous=before, during=" > ".join(v for v, _ in groupby(clips)),
                   newStarts=new_starts, afterStep=after[0] if after else None,
                   afterPhase=after[1] if after else None, afterClip=after[2] if after else None,
                   action=row.get("used"), interruption=row.get("interruption"))


def audit(folder):
    def read(name):
        with (folder / name).open(encoding="utf-8-sig", newline="") as f:
            return list(csv.DictReader(f))
    report, = (folder / "MoveReports").glob("*.json")
    data = json.loads(report.read_text("utf-8-sig"))
    frames = timeline(read("frames.csv"), read("motor.csv"))
    return list(inspect(folder.parent.name, data["moves"], frames))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("output", type=Path)
    parser.add_argument("trials", nargs="+", type=Path)
    args = parser.parse_args()
    if len(set(f.resolve() for f in args.trials)) != len(args.trials):
        raise ValueError("Repeated recording")
    combined = []
    for trial in args.trials:
        rows = audit(trial / "match")
        seen = [r for r in rows if r["newStarts"] is not None]
        print(trial.name, "observed", len(seen), "of", len(rows),
              "new starts", sum(r["newStarts"] for r in seen))
        combined.extend(rows)
    if not combined:
        raise ValueError("No wait intervals")
    with args.output.open("w", encoding="utf-8-sig", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=list(combined[0]))
        writer.writeheader()
        writer.writerows(combined)


if __name__ == "__main__":
    main()

