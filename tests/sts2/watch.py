"""Read-only progress sampler for a running playtest.py --finish session."""

import argparse
from datetime import datetime
import json
from pathlib import Path
import re
import time

from bridge import Bridge, discovery


def last_id(path, pattern):
    with path.open("rb") as f:
        f.seek(max(f.seek(0, 2) - 131072, 0))
        matches = re.findall(pattern, f.read())
    return int(matches[-1]) if matches else None


def sample(out, entry):
    folder = out / entry["slot"]
    state = Bridge(entry["pid"], entry["profile"]).call("state")
    run = state.get("run", {})
    return dict(slot=entry["slot"], seed=run.get("seed"), act=run.get("act"), floor=run.get("floor"),
                room=state.get("room"), screen=state.get("screen"), round=state.get("combat", {}).get("round"),
                hp=[p["hp"] for p in state.get("players", [])],
                decision=last_id(folder / "advisor.log", rb"decision #(\d+)"),
                checksum=last_id(folder / "game.log", rb"\[ChecksumTracker\] Generating checksum.*? id: (\d+)\r?\n"))


def watch(out):
    instances = json.loads((out / "instances.json").read_text(encoding="utf-8"))
    previous = None
    last_change = time.monotonic()
    with (out / "progress.jsonl").open("a", encoding="utf-8") as log:
        while any(discovery(x["pid"]).exists() for x in instances):
            now = datetime.now().astimezone().isoformat(timespec="seconds")
            rows = []
            for entry in instances:
                try:
                    rows.append(sample(out, entry))
                except (OSError, ValueError, RuntimeError, KeyError) as exc:
                    rows.append(dict(slot=entry["slot"], error=str(exc)))
            # Votes and repeated retries can generate new decisions without advancing the game.
            if all(r.get("seed") for r in rows):
                key = [(r["floor"], r["room"], r["round"], r["hp"], r["checksum"]) for r in rows]
                if key != previous:
                    previous = key
                    last_change = time.monotonic()
            idle = round(time.monotonic() - last_change)
            print(json.dumps(dict(at=now, idle=idle, rows=rows)), file=log, flush=True)
            if idle >= 120:
                print(f"{now} Check logs: no observed team progress for {idle}s", flush=True)
            time.sleep(10)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("out", type=Path, help="Logs folder printed by playtest.py after all PIDs are listed")
    watch(parser.parse_args().out)
