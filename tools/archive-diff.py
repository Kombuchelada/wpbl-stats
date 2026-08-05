#!/usr/bin/env python3
"""Compare what two recorders put in the Archive.

The .NET capture service replaces `capture.py`, and "it lost nothing" is a claim
about bytes (ADR-0003, issue #45). This is how that claim is checked: it reduces
an archive directory to a digest of *what the provider said* — the response
bodies and the websocket frames — and diffs two of them.

The reduction is the whole point, because two recorders running side by side
disagree about a great deal that is not a difference in what they recorded:

  * **Filenames.** Every REST snapshot is named for the instant it was taken, so
    no two are ever named alike. Bodies are compared by content, deduplicated per
    prefix — the provider served one schedule and both archives hold it, however
    many times each happened to poll.
  * **`received_at`.** Capture's note of when a frame arrived, not part of it.
  * **Poll and snapshot cadence.** Configurable on both sides and never in step;
    it decides how many copies of an unchanged body land, not which bodies.
  * **Connection vocabulary.** The port emits `disconnected` for a clean remote
    close, which `capture.py` has no equivalent for (it has `open`, `error` and
    `close`). These are each recorder's own notes about its socket, so they are
    reported as advisory rather than compared as payload.

What is compared as payload is exactly what cannot be recaptured: every response
body, and every frame's `raw` text in the order it arrived. A difference there is
a difference in what the season's archive will contain.

Against the live feed (#52) the two recorders connect at different moments, and
the provider replays the current state to whoever has just subscribed — so each
archive holds its own `subscribed` and `*_snapshot` frames around each of its own
connections, and only one of them has the frames from before the other connected.
Scope such a run with `--game` and `--frames-only`, and read the one-sided lines
around a connection boundary as what they are. What would be a finding is a frame
present in one archive and absent from the other *while both were connected*.

Usage:
    python3 tools/archive-diff.py <archive-a> <archive-b> [--strict]
    python3 tools/archive-diff.py <a> <b> --game <id> --frames-only   # a live game day
    python3 tools/archive-diff.py <archive> --digest                  # one side only

Exit status:
    0   the payloads agree (advisory differences may still be printed)
    1   the payloads differ, or --strict and the advisory notes differ
"""

from __future__ import annotations

import argparse
import difflib
import hashlib
import json
import sys
from collections import Counter
from pathlib import Path


def sha(data: bytes) -> str:
    return "sha256:" + hashlib.sha256(data).hexdigest()[:16]


def rest_lines(root: Path, games: set[str]) -> tuple[list[str], list[str]]:
    """Response bodies, deduplicated per prefix; snapshot counts as advisory."""
    payload: set[str] = set()
    counts: Counter[str] = Counter()

    for path in sorted((root / "rest").rglob("*")):
        if not path.is_file() or path.name.startswith(".") or path.suffix == ".part":
            continue
        parts = path.parent.relative_to(root).parts
        # Scoped to games means those games' own snapshots and nothing else:
        # rest/games is the whole schedule, which belongs to no one game. Matched on
        # the path component rather than on how a key ends — game ids are opaque
        # strings, and one can perfectly well be the tail of another.
        if games and not (len(parts) == 3 and parts[1] == "boxscore" and parts[2] in games):
            continue
        prefix = "/".join(parts)
        payload.add(f"{prefix} body {sha(path.read_bytes())}")
        counts[prefix] += 1

    notes = [f"{prefix} snapshots {count}" for prefix, count in sorted(counts.items())]
    return sorted(payload), notes


def ws_lines(root: Path, games: set[str]) -> tuple[list[str], list[str]]:
    """Frames in arrival order; connection events and type hints as advisory."""
    payload: list[str] = []
    notes: list[str] = []

    for game_dir in sorted(p for p in (root / "ws").glob("*") if p.is_dir()):
        game = game_dir.name
        if games and game not in games:
            continue
        events: Counter[str] = Counter()
        hints: Counter[str] = Counter()
        index = 0

        # One log per UTC day, in key order: the same order the Archive promises
        # its readers, so a capture spanning midnight reads oldest-to-newest.
        for log in sorted(game_dir.glob("*.jsonl")):
            for line in log.read_text(encoding="utf-8").splitlines():
                if not line:
                    continue
                envelope = json.loads(line)
                kind = envelope.get("kind")
                if kind == "frame":
                    index += 1
                    binary = " binary" if envelope.get("binary") else ""
                    payload.append(
                        f"ws/{game} frame {index:05d}{binary} "
                        f"{sha(envelope['raw'].encode('utf-8'))}")
                    hints[envelope.get("type_hint") or "-"] += 1
                elif kind == "connection":
                    events[envelope.get("event") or "-"] += 1

        notes += [f"ws/{game} connection {event} {count}" for event, count in sorted(events.items())]
        notes += [f"ws/{game} type_hint {hint} {count}" for hint, count in sorted(hints.items())]
        notes.append(f"ws/{game} frames {index}")

    return payload, notes


def other_lines(root: Path) -> list[str]:
    """Anything in the directory that is not an Archive object under a known
    prefix — a stray log, a lock file, a sync ledger. Advisory, but never
    silently dropped: a key nobody compares is a key nobody notices."""
    known = {"rest", "ws"}
    return sorted(
        f"other {path.relative_to(root).as_posix()}"
        for path in root.rglob("*")
        if path.is_file()
        and path.relative_to(root).parts[0] not in known
        and not path.name.startswith("."))


def digest(root: Path, games: set[str], frames_only: bool) -> tuple[list[str], list[str]]:
    if not root.is_dir():
        raise SystemExit(f"{root} is not a directory")
    rest_payload, rest_notes = rest_lines(root, games)
    ws_payload, ws_notes = ws_lines(root, games)
    if frames_only:
        # REST snapshots taken at different instants of a live game hold different
        # bodies by definition, and both are correct — comparing them says only
        # that the two recorders polled at different moments, which is not news.
        # The frames are the half that cannot be re-fetched, so they are the half
        # a live comparison is about; the bodies stay visible as notes.
        rest_notes = [f"rest bodies not compared (--frames-only): {len(rest_payload)} distinct"] + rest_notes
        rest_payload = []
    return rest_payload + ws_payload, rest_notes + ws_notes + other_lines(root)


def report(name: str, a: list[str], b: list[str], label_a: str, label_b: str) -> bool:
    """Prints a unified diff of one section. True when the two agree."""
    delta = list(difflib.unified_diff(a, b, fromfile=f"{label_a} ({name})",
                                      tofile=f"{label_b} ({name})", lineterm="", n=1))
    if not delta:
        print(f"{name}: identical ({len(a)} line(s))")
        return True
    print("\n".join(delta))
    return False


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__,
                                     formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("a", type=Path, help="an archive directory")
    parser.add_argument("b", type=Path, nargs="?",
                        help="the archive directory to compare it with (not needed with --digest)")
    parser.add_argument("--strict", action="store_true",
                        help="fail on advisory differences too (connection vocabulary, cadence)")
    parser.add_argument("--digest", action="store_true",
                        help="print one archive's digest instead of diffing two")
    parser.add_argument("--game", action="append", metavar="ID", default=[],
                        help="compare only this game; repeatable. Two long-lived archives "
                             "hold different seasons of history, so a live comparison (#52) "
                             "scopes itself to the game days it is about")
    parser.add_argument("--frames-only", action="store_true",
                        help="compare websocket frames only. The right mode against the live "
                             "feed, where each recorder's REST snapshots are taken at its own "
                             "instants and their bodies differ without either being wrong")
    args = parser.parse_args()
    games = set(args.game)

    if args.digest:
        payload, notes = digest(args.a, games, args.frames_only)
        print("\n".join(payload + [f"# {note}" for note in notes]))
        return 0

    if args.b is None:
        parser.error("two archives are needed to diff; pass --digest for one")

    payload_a, notes_a = digest(args.a, games, args.frames_only)
    payload_b, notes_b = digest(args.b, games, args.frames_only)

    payloads_agree = report("payload", payload_a, payload_b, str(args.a), str(args.b))
    notes_agree = report("notes", notes_a, notes_b, str(args.a), str(args.b))

    if not payloads_agree:
        print("\nDIFFER: the two archives do not hold the same provider bytes.")
        return 1
    if not notes_agree:
        print("\nAGREE on payload. The notes above differ, which is expected while both "
              "recorders run — see this file's header before reading one as a fault.")
        return 1 if args.strict else 0

    print("\nAGREE: same bodies, same frames, same order.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
