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
Scope such a run with `--game`, `--day` and `--frames-only`, and read the one-sided
lines around a connection boundary as what they are. What would be a finding is a
frame present in one archive and absent from the other *while both were connected*.

`--game` alone is not enough scoping for a live day. The port stays subscribed to
a finished game for `Capture__ReconciliationDays` (twelve) to hear late
corrections, so one game id spans a fortnight of frame logs and the two archives
hold different fortnights of it. Unscoped by day, the game day being examined is a
few hundred lines inside a few thousand, and the diff is unreadable exactly when it
matters. `--day` takes the UTC dates the frame logs are named for.

**A night game needs both of its dates.** First pitch here is 22:30Z or 23:30Z, so a session
runs past midnight UTC and the Archive splits one unbroken subscription across two logs.
`--day` is repeatable for exactly this reason, and one date where the session had two is not
a narrower comparison — it is a comparison that silently skips the first innings and can
report agreement over the hours nobody looked at.

Usage:
    python3 tools/archive-diff.py <archive-a> <archive-b> [--strict]
    python3 tools/archive-diff.py <a> <b> --game <id> \
        --day 2026-08-12 --day 2026-08-13 --frames-only      # a night game, both dates
    python3 tools/archive-diff.py <archive> --digest                  # one side only

Exit status:
    0   the payloads agree (advisory differences may still be printed)
    1   the payloads differ, or --strict and the advisory notes differ, or the scope
        matched nothing on either side — which is not agreement and must not read as it
"""

from __future__ import annotations

import argparse
import difflib
import hashlib
import json
import sys
from collections import Counter
from datetime import date
from pathlib import Path


def sha(data: bytes) -> str:
    return "sha256:" + hashlib.sha256(data).hexdigest()[:16]


def in_days(stamp: str, days: set[str]) -> bool:
    """Whether an archive stamp — `20260813T221530.123456Z` — falls on one of the
    given UTC dates. Both the REST snapshot names and the frame log names carry the
    same date, in the same order, differing only in the dashes."""
    return not days or stamp[:8] in {day.replace("-", "") for day in days}


def is_stamped(name: str) -> bool:
    """Whether a filename opens with an archive stamp's eight-digit date."""
    return len(name) >= 8 and name[:8].isdigit()


def rest_lines(root: Path, games: set[str], days: set[str]) -> tuple[list[str], list[str]]:
    """Response bodies, deduplicated per prefix; snapshot counts as advisory."""
    payload: set[str] = set()
    counts: Counter[str] = Counter()

    for path in sorted((root / "rest").rglob("*")):
        if not path.is_file() or path.name.startswith(".") or path.suffix == ".part":
            continue
        if not in_days(path.name, days):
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


def ws_lines(root: Path, games: set[str], days: set[str]) -> tuple[list[str], list[str]]:
    """Frames in arrival order; connection events and type hints as advisory."""
    payload: list[str] = []
    notes: list[str] = []

    for game_dir in sorted(p for p in (root / "ws").glob("*") if p.is_dir()):
        game = game_dir.name
        if games and game not in games:
            continue
        # One log per UTC day, in key order: the same order the Archive promises
        # its readers, so a capture spanning midnight reads oldest-to-newest.
        logs = [log for log in sorted(game_dir.glob("*.jsonl"))
                if in_days(log.stem.replace("-", ""), days)]
        # Scoped to days this game has none of, it is not a game with no frames —
        # it is a game the run is not about, and a `frames 0` note claiming
        # otherwise is the kind of line someone reads as a finding.
        if days and not logs:
            continue

        events: Counter[str] = Counter()
        hints: Counter[str] = Counter()
        index = 0

        for log in logs:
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


def other_lines(root: Path, days: set[str]) -> list[str]:
    """Anything in the directory that is not an Archive object under a known
    prefix — a stray log, a lock file, a sync ledger. Advisory, but never
    silently dropped: a key nobody compares is a key nobody notices.

    `--day` narrows the stamped ones, since a scoped run listing a fortnight of
    stray snapshots buries the day it is about. It never narrows the *unstamped*
    ones — `capture.log`, a lock file — because those carry no date to be outside
    the scope, and dropping them for lack of one is the silence this exists to
    prevent."""
    known = {"rest", "ws"}
    return sorted(
        f"other {path.relative_to(root).as_posix()}"
        for path in root.rglob("*")
        if path.is_file()
        and path.relative_to(root).parts[0] not in known
        and not path.name.startswith(".")
        and (not is_stamped(path.name) or in_days(path.name, days)))


def digest(root: Path, games: set[str], days: set[str],
           frames_only: bool) -> tuple[list[str], list[str]]:
    if not root.is_dir():
        raise SystemExit(f"{root} is not a directory")
    rest_payload, rest_notes = rest_lines(root, games, days)
    ws_payload, ws_notes = ws_lines(root, games, days)
    if frames_only:
        # REST snapshots taken at different instants of a live game hold different
        # bodies by definition, and both are correct — comparing them says only
        # that the two recorders polled at different moments, which is not news.
        # The frames are the half that cannot be re-fetched, so they are the half
        # a live comparison is about; the bodies stay visible as notes.
        rest_notes = [f"rest bodies not compared (--frames-only): {len(rest_payload)} distinct"] + rest_notes
        rest_payload = []
    return rest_payload + ws_payload, rest_notes + ws_notes + other_lines(root, days)


def empty_scope(games: set[str], days: set[str]) -> str:
    """The message for a scope that selected nothing. A night game scoped to one of
    its two dates is the near miss worth naming here: that one is not empty, it is
    half, and nothing but the dates will tell you."""
    return (f"EMPTY: nothing matched "
            f"{'games ' + ', '.join(sorted(games)) if games else 'any game'}"
            f"{' on ' + ', '.join(sorted(days)) if days else ''}. Nothing was compared — "
            f"check the id, and remember a session past midnight UTC needs both --day dates.")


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
    parser.add_argument("--day", action="append", metavar="YYYY-MM-DD", default=[],
                        help="compare only this UTC date; repeatable. A game id spans as "
                             "many days as the port stays subscribed for reconciliation, so "
                             "--game alone does not scope a live-day comparison to the day")
    parser.add_argument("--frames-only", action="store_true",
                        help="compare websocket frames only. The right mode against the live "
                             "feed, where each recorder's REST snapshots are taken at its own "
                             "instants and their bodies differ without either being wrong")
    args = parser.parse_args()
    games = set(args.game)
    days = set(args.day)
    for day in sorted(days):
        # A typo here silently scopes the run to nothing, and nothing compares equal
        # to nothing — the one shape this tool must never report as agreement. Parsed
        # rather than pattern-matched: `2026-13-45` is shaped like a date and is not
        # one, and `str.isdigit` is true of superscripts and other Unicode digits that
        # would go on to match no filename ever written.
        try:
            if day != date.fromisoformat(day).isoformat():
                raise ValueError(day)
        except ValueError:
            parser.error(f"--day wants a real UTC date as YYYY-MM-DD, got {day!r}")

    if args.digest:
        payload, notes = digest(args.a, games, days, args.frames_only)
        # Same reason as the diff path below: a scope that selected nothing prints
        # nothing, and nothing looks exactly like a quiet day rather than a typo.
        if not payload:
            print(empty_scope(games, days))
            return 1
        print("\n".join(payload + [f"# {note}" for note in notes]))
        return 0

    if args.b is None:
        parser.error("two archives are needed to diff; pass --digest for one")

    payload_a, notes_a = digest(args.a, games, days, args.frames_only)
    payload_b, notes_b = digest(args.b, games, days, args.frames_only)

    # An empty digest on both sides is the signature of a scope that selected
    # nothing — a game id that never existed, a date with no games — and it would
    # otherwise print "AGREE: same bodies, same frames, same order" over two
    # archives nobody looked at.
    if not payload_a and not payload_b:
        print(empty_scope(games, days))
        return 1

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
