#!/usr/bin/env python3
"""Read what the capture worker has archived. Stdlib only, read-only.

    python3 tools/inspect_archive.py                 # what's been captured
    python3 tools/inspect_archive.py --follow         # live tail, all active games
    python3 tools/inspect_archive.py --follow <id>    # live tail, one game
    python3 tools/inspect_archive.py --plays <id>     # play-by-play so far
    python3 tools/inspect_archive.py --raw <id> -n 5  # last N raw frames, pretty-printed

This only ever reads the archive on disk — it never touches the network, so it
is safe to run against a live capture.
"""

from __future__ import annotations

import argparse
import json
import time
from pathlib import Path

# A game dir with only these has been connected to but never sent live data.
QUIET_FRAME_COUNT = 5


def iter_lines(path: Path):
    with path.open(encoding="utf-8") as handle:
        for line in handle:
            line = line.strip()
            if not line:
                continue
            try:
                yield json.loads(line)
            except json.JSONDecodeError:
                continue


def boxscore_of(record: dict) -> dict | None:
    """Pull the boxscore out of whichever envelope shape this frame is."""
    if record.get("kind") != "frame" or "raw" not in record:
        return None
    try:
        envelope = json.loads(record["raw"])
    except (json.JSONDecodeError, TypeError):
        return None
    data = envelope.get("data")
    if not isinstance(data, dict):
        return None
    for key in ("new_value", "boxscore"):
        candidate = data.get(key)
        if isinstance(candidate, dict) and "status" in candidate:
            return candidate
    return data if "status" in data else None


def describe(box: dict) -> str:
    status = box.get("status", {})
    teams = {t.get("side"): t.get("name", "?") for t in box.get("teams") or []}
    away, home = teams.get("away", "away"), teams.get("home", "home")
    line = (f"{away} {status.get('away_runs', 0)} — {status.get('home_runs', 0)} {home}"
            f"   [{box.get('game_status', '?')}]")
    if not status.get("complete") and status.get("batter_name"):
        line += (f"\n    {status.get('half', '')} {status.get('inning', '')}, "
                 f"{status.get('outs', 0)} out — {status['batter_name']} "
                 f"vs {status.get('pitcher_name', '?')} "
                 f"({status.get('balls', 0)}-{status.get('strikes', 0)})")
    return line


def latest_boxscore(path: Path) -> dict | None:
    found = None
    for record in iter_lines(path):
        box = boxscore_of(record)
        if box:
            found = box
    return found


def game_files(root: Path) -> list[Path]:
    return sorted((root / "ws").glob("*/*.jsonl"))


def summarize(root: Path) -> int:
    files = game_files(root)
    if not files:
        print(f"nothing captured under {root}/ws yet")
        return 1

    active, quiet = [], 0
    for path in files:
        count = sum(1 for _ in iter_lines(path))
        (active.append((path, count)) if count > QUIET_FRAME_COUNT else None)
        quiet += count <= QUIET_FRAME_COUNT

    total_bytes = sum(f.stat().st_size for f in root.rglob("*") if f.is_file())
    print(f"archive: {root}  ({total_bytes / 1_048_576:.1f} MB, "
          f"{len(files)} game(s) connected, {quiet} with no live data)\n")

    for path, count in sorted(active, key=lambda p: -p[1]):
        game_id = path.parent.name
        box = latest_boxscore(path)
        print(f"● {game_id}   {count} frames   {path}")
        if box:
            print(f"    {describe(box)}")
            print(f"    plays: {len(box.get('plays') or [])}")
        print()

    snapshots = len(list((root / "rest" / "boxscore").glob("*/*.json"))) if (root / "rest").exists() else 0
    polls = len(list((root / "rest" / "games").glob("*.json"))) if (root / "rest").exists() else 0
    print(f"REST backstop: {polls} schedule poll(s), {snapshots} boxscore snapshot(s)")
    return 0


def show_plays(root: Path, game_id: str) -> int:
    files = sorted((root / "ws" / game_id).glob("*.jsonl")) if (root / "ws" / game_id).exists() else []
    if not files:
        print(f"no capture for {game_id}")
        return 1
    box = None
    for f in files:
        box = latest_boxscore(f) or box
    if not box:
        print(f"{game_id}: connected, but no boxscore captured yet")
        return 1
    print(describe(box), "\n")
    for play in box.get("plays") or []:
        narrative = (play.get("narrative") or "").strip()
        if not narrative:
            continue
        half = (play.get("half") or "")[:3]
        marker = "*" if play.get("is_scoring_play") else " "
        print(f"{marker} [{play.get('inning', '?')}{half}] {narrative}")
    return 0


def show_raw(root: Path, game_id: str, count: int) -> int:
    files = sorted((root / "ws" / game_id).glob("*.jsonl")) if (root / "ws" / game_id).exists() else []
    if not files:
        print(f"no capture for {game_id}")
        return 1
    records = [r for f in files for r in iter_lines(f)][-count:]
    for record in records:
        raw = record.pop("raw", None)
        print(json.dumps(record, indent=2))
        if raw:
            try:
                # Truncate: a single boxscore_updated is ~77KB of mostly repeat.
                text = json.dumps(json.loads(raw), indent=2)
            except (json.JSONDecodeError, TypeError):
                text = str(raw)
            print(text[:4000] + ("\n  … truncated" if len(text) > 4000 else ""))
        print("-" * 60)
    return 0


def follow(root: Path, game_id: str | None) -> int:
    """Tail new frames as the capture worker writes them."""
    targets = ([root / "ws" / game_id] if game_id
               else [p.parent for p in game_files(root)])
    offsets: dict[Path, int] = {}

    def current_files() -> list[Path]:
        found = []
        for directory in targets:
            if directory.exists():
                found.extend(sorted(directory.glob("*.jsonl")))
        return found

    # Start at the end — we want what happens from now on.
    for path in current_files():
        offsets[path] = path.stat().st_size

    print(f"following {game_id or 'all games'} … ctrl-c to stop\n", flush=True)
    try:
        while True:
            for path in current_files():
                start = offsets.get(path, 0)
                size = path.stat().st_size
                if size <= start:
                    offsets[path] = size  # truncated or unchanged
                    continue
                with path.open(encoding="utf-8") as handle:
                    handle.seek(start)
                    chunk = handle.read()
                    offsets[path] = handle.tell()
                for line in chunk.splitlines():
                    if not line.strip():
                        continue
                    try:
                        record = json.loads(line)
                    except json.JSONDecodeError:
                        continue
                    render_frame(path.parent.name, record)
            time.sleep(1.0)
    except KeyboardInterrupt:
        print("\nstopped")
    return 0


def render_frame(game_id: str, record: dict) -> None:
    when = record.get("received_at", "")[11:19]
    kind = record.get("type_hint") or f"{record.get('kind')}:{record.get('event', '')}"
    box = boxscore_of(record)
    head = f"{when}  {game_id[:8]}  {kind}"
    if not box:
        print(head, flush=True)
        return
    status = box.get("status", {})
    plays = box.get("plays") or []
    latest = ""
    for play in reversed(plays):
        if (play.get("narrative") or "").strip():
            latest = play["narrative"].strip()
            break
    # Deltas fire on count and base-state changes too, not only on new plays —
    # without the count and outs the tail looks frozen between at-bats.
    print(f"{head}   {status.get('away_runs', 0)}-{status.get('home_runs', 0)} "
          f"{status.get('half', '')} {status.get('inning', '')} "
          f"· {status.get('outs', 0)} out · {status.get('balls', 0)}-{status.get('strikes', 0)} "
          f"· {len(plays)} plays", flush=True)
    at_bat = status.get("batter_name")
    if at_bat:
        print(f"          {at_bat} vs {status.get('pitcher_name', '?')}", flush=True)
    elif latest:
        print(f"          {latest}", flush=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__,
                                     formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--archive-dir", type=Path, default=Path("archive"))
    parser.add_argument("--follow", nargs="?", const="", metavar="GAME_ID",
                        help="tail new frames; optionally limit to one game")
    parser.add_argument("--plays", metavar="GAME_ID", help="print play-by-play so far")
    parser.add_argument("--raw", metavar="GAME_ID", help="dump the last N frames verbatim")
    parser.add_argument("-n", type=int, default=3, help="how many frames for --raw (default 3)")
    args = parser.parse_args()

    root = args.archive_dir
    if not root.exists():
        print(f"no archive at {root}")
        return 1
    if args.plays:
        return show_plays(root, args.plays)
    if args.raw:
        return show_raw(root, args.raw, args.n)
    if args.follow is not None:
        return follow(root, args.follow or None)
    return summarize(root)


if __name__ == "__main__":
    raise SystemExit(main())
