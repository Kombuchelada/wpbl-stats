#!/usr/bin/env python3
"""Capture-first archiver for the official WPBL stats feed.

RETIRED as a running service on 2026-08-14 (#54). It recorded the feed first and
was the backstop while the .NET capture service took over; #52 compared the two
across eight live game days and found the port recorded a superset — including a
whole game this one lost. Its user unit is gone from Homelab and from this repo,
and nothing starts it any more.

The file stays, deliberately: it is the only independent description of what the
feed does, and the side-by-side apparatus still runs it against a replay server
(`scripts/capture-side-by-side.sh`). Run it by hand if you need it; do not put it
back on a timer without a reason that survives docs/capture-side-by-side.md
§ "What it found".

Throwaway tooling. The inaugural season only happens once, and the websocket
stream is the part that cannot be backfilled — REST boxscores will still be
there next week, but `boxscore_updated` deltas and any `tracking_activity`
events exist only for whoever is connected at the time.

So this does as little as possible: it discovers games, connects to their
websocket channels, and writes every frame to disk verbatim. It does not parse,
normalize, or interpret anything. Parsing is a decision we can revise later;
data we failed to capture is gone.

Usage:
    python3 tools/capture.py                    # watch the schedule, capture live games
    python3 tools/capture.py --game <id> ...    # force specific games
    python3 tools/capture.py --all              # every game on the schedule
    python3 tools/capture.py --base-url URL     # a stand-in feed, for the side-by-side

Layout under --archive-dir (default ./archive, gitignored):

    rest/games/<ts>.json                  each /v1/games poll, verbatim
    rest/boxscore/<game_id>/<ts>.json     periodic boxscore snapshots, verbatim
    ws/<game_id>/<date>.jsonl             one line per websocket frame
"""

from __future__ import annotations

import argparse
import asyncio
import contextlib
import fcntl
import json
import logging
import os
import signal
import sys
from datetime import datetime, timedelta, timezone
from pathlib import Path

import aiohttp
import websockets

HOST = "stats.womensprobaseballleague.com"
# Rebound by --base-url, and by nothing else. The port to .NET has to be proved to lose
# nothing, and that proof is both recorders reading the same replayed traffic (#45) — so
# this one tool that predates the abstraction gets to be pointed somewhere else too. The
# default is the real feed, so an ordinary run is unchanged.
BASE = f"https://{HOST}"
WS_BASE = f"wss://{HOST}/v1/ws"
USER_AGENT = "wpbl-stats-capture/0.1 (archival; contact via github.com/Kombuchelada/wpbl-stats)"

# Connect this long before first pitch, and keep listening this long after a
# game reports complete — status transitions have been observed to lag, and a
# spurious reconnect is far cheaper than a missed frame.
PRE_GAME_LEAD = timedelta(minutes=45)
POST_GAME_GRACE = timedelta(minutes=30)
STALE_GAME_CUTOFF = timedelta(hours=8)

log = logging.getLogger("capture")


def utcnow() -> datetime:
    return datetime.now(timezone.utc)


def stamp() -> str:
    """Filename-safe UTC timestamp, sorts lexically."""
    return utcnow().strftime("%Y%m%dT%H%M%S.%fZ")


def parse_ts(value: str | None) -> datetime | None:
    if not value:
        return None
    try:
        return datetime.fromisoformat(value.replace("Z", "+00:00"))
    except ValueError:
        return None


@contextlib.contextmanager
def single_instance(archive_dir: Path):
    """Refuse to run twice against the same archive.

    Two instances subscribe to the same channels and both write every frame, so
    the archive silently gains duplicates — cheap to cause (a forgotten shell,
    an overlapping systemd restart) and annoying to unpick afterwards, since
    snapshot frames carry no sequence number to dedupe on.
    """
    archive_dir.mkdir(parents=True, exist_ok=True)
    lock_path = archive_dir / ".capture.lock"
    handle = lock_path.open("w")
    try:
        fcntl.flock(handle, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except OSError:
        handle.close()
        raise SystemExit(
            f"another capture is already running against {archive_dir} "
            f"(lock: {lock_path}). Stop it first, or pass a different --archive-dir."
        )
    handle.write(f"{os.getpid()}\n")
    handle.flush()
    try:
        yield
    finally:
        with contextlib.suppress(Exception):
            fcntl.flock(handle, fcntl.LOCK_UN)
            handle.close()
            lock_path.unlink()


def write_verbatim(path: Path, body: bytes) -> None:
    """Write a response body exactly as received. Never re-serialize."""
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(path.suffix + ".part")
    tmp.write_bytes(body)
    tmp.rename(path)


class Archive:
    """Append-only sink. Line-buffered and flushed per frame so an abrupt kill
    costs at most the frame in flight."""

    def __init__(self, root: Path):
        self.root = root
        self._handles: dict[Path, object] = {}

    def append_frame(self, game_id: str, envelope: dict) -> None:
        day = utcnow().strftime("%Y-%m-%d")
        path = self.root / "ws" / game_id / f"{day}.jsonl"
        handle = self._handles.get(path)
        if handle is None:
            path.parent.mkdir(parents=True, exist_ok=True)
            handle = path.open("a", encoding="utf-8")
            self._handles[path] = handle
        handle.write(json.dumps(envelope, ensure_ascii=False, separators=(",", ":")) + "\n")
        handle.flush()

    def close(self) -> None:
        for handle in self._handles.values():
            with contextlib.suppress(Exception):
                handle.close()
        self._handles.clear()


async def fetch_raw(session: aiohttp.ClientSession, path: str) -> tuple[int, bytes]:
    async with session.get(f"{BASE}{path}", headers={"Accept": "application/json"}) as resp:
        return resp.status, await resp.read()


async def poll_schedule(session: aiohttp.ClientSession, archive: Archive) -> list[dict]:
    """Fetch /v1/games, archive it verbatim, return the parsed game list.

    The archived copy is the artifact; the parsed return value is only used to
    decide what to connect to.
    """
    status, body = await fetch_raw(session, "/v1/games")
    if status != 200:
        log.warning("schedule poll returned HTTP %s", status)
        return []
    write_verbatim(archive.root / "rest" / "games" / f"{stamp()}.json", body)
    try:
        return json.loads(body).get("games", [])
    except (json.JSONDecodeError, AttributeError):
        log.warning("schedule poll returned unparseable body (%d bytes) — archived anyway", len(body))
        return []


async def snapshot_boxscore(session: aiohttp.ClientSession, archive: Archive, game_id: str) -> None:
    """Belt-and-braces REST snapshot, in case a delta was missed."""
    status, body = await fetch_raw(session, f"/v1/games/{game_id}/boxscore")
    if status != 200:
        log.warning("[%s] boxscore snapshot HTTP %s", game_id, status)
        return
    write_verbatim(archive.root / "rest" / "boxscore" / game_id / f"{stamp()}.json", body)


def should_capture(game: dict, now: datetime) -> bool:
    """Is this game worth holding a socket open for right now?"""
    status = (game.get("status") or "").lower()
    if "in progress" in status or "delay" in status:
        return True

    start = parse_ts(game.get("scheduled_start"))
    if start is None:
        return False

    if "final" in status or "complete" in status:
        # Keep listening briefly — late corrections and trailing frames are real.
        ended = parse_ts(game.get("completed_at")) or start
        return now - ended < POST_GAME_GRACE

    # Not started: connect ahead of first pitch, but don't camp on a ghost
    # schedule entry that will never transition (see docs/api-recon.md).
    return start - PRE_GAME_LEAD <= now <= start + STALE_GAME_CUTOFF


class GameCapture:
    """Holds one websocket open for one game, reconnecting until told to stop."""

    def __init__(self, game_id: str, archive: Archive, session: aiohttp.ClientSession,
                 snapshot_interval: float):
        self.game_id = game_id
        self.archive = archive
        self.session = session
        self.snapshot_interval = snapshot_interval
        self.frames = 0

    async def run(self, stop: asyncio.Event) -> None:
        snapshotter = asyncio.create_task(self._snapshot_loop(stop))
        try:
            await self._socket_loop(stop)
        finally:
            # Mark the session boundary even when cancelled, so a reader can tell
            # "capture ended here" apart from "the feed went quiet".
            self._record("connection", {"event": "close", "frames": self.frames})
            snapshotter.cancel()
            with contextlib.suppress(asyncio.CancelledError):
                await snapshotter

    async def _snapshot_loop(self, stop: asyncio.Event) -> None:
        while not stop.is_set():
            try:
                await snapshot_boxscore(self.session, self.archive, self.game_id)
            except Exception as exc:  # never let a snapshot failure kill the socket
                log.warning("[%s] snapshot failed: %s", self.game_id, exc)
            with contextlib.suppress(asyncio.TimeoutError):
                await asyncio.wait_for(stop.wait(), timeout=self.snapshot_interval)

    async def _socket_loop(self, stop: asyncio.Event) -> None:
        channels = f"game:{self.game_id},boxscore:{self.game_id}"
        url = f"{WS_BASE}?channels={channels.replace(':', '%3A').replace(',', '%2C')}"
        backoff = 1.0

        while not stop.is_set():
            try:
                async with websockets.connect(
                    url,
                    origin=BASE,
                    extra_headers={"User-Agent": USER_AGENT},
                    max_size=None,          # never truncate a frame
                    ping_interval=20,
                    ping_timeout=20,
                ) as socket:
                    log.info("[%s] connected", self.game_id)
                    self._record("connection", {"event": "open", "url": url})
                    backoff = 1.0
                    async for raw in socket:
                        self._record("frame", None, raw)
            except asyncio.CancelledError:
                raise
            except Exception as exc:
                self._record("connection", {"event": "error", "detail": repr(exc)})
                log.warning("[%s] socket dropped (%s) — retry in %.0fs",
                            self.game_id, type(exc).__name__, backoff)

            if stop.is_set():
                break
            with contextlib.suppress(asyncio.TimeoutError):
                await asyncio.wait_for(stop.wait(), timeout=backoff)
            backoff = min(backoff * 2, 30.0)

        log.info("[%s] stopped after %d frames", self.game_id, self.frames)

    def _record(self, kind: str, meta: dict | None, raw: str | bytes | None = None) -> None:
        """Archive one line. The frame is stored as the exact text received —
        parsing happens downstream, never here."""
        envelope: dict = {
            "received_at": utcnow().isoformat().replace("+00:00", "Z"),
            "game_id": self.game_id,
            "kind": kind,
        }
        if meta:
            envelope.update(meta)
        if raw is not None:
            if isinstance(raw, bytes):
                envelope["binary"] = True
                envelope["raw"] = raw.hex()
            else:
                envelope["raw"] = raw
            self.frames += 1
            # Surface the envelope type for tailing convenience only. If this
            # ever fails, the raw text is still on disk untouched.
            with contextlib.suppress(Exception):
                envelope["type_hint"] = json.loads(raw).get("type")
        self.archive.append_frame(self.game_id, envelope)


async def supervise(args: argparse.Namespace, stop: asyncio.Event) -> None:
    archive = Archive(args.archive_dir)
    timeout = aiohttp.ClientTimeout(total=30)
    active: dict[str, tuple[asyncio.Task, asyncio.Event]] = {}

    async with aiohttp.ClientSession(timeout=timeout,
                                     headers={"User-Agent": USER_AGENT}) as session:
        try:
            while not stop.is_set():
                games = await poll_schedule(session, archive)
                now = utcnow()

                if args.game:
                    wanted = set(args.game)
                elif args.all:
                    wanted = {g["game_id"] for g in games if g.get("game_id")}
                else:
                    wanted = {g["game_id"] for g in games
                              if g.get("game_id") and should_capture(g, now)}

                for game_id in wanted - active.keys():
                    child_stop = asyncio.Event()
                    capture = GameCapture(game_id, archive, session, args.snapshot_interval)
                    active[game_id] = (asyncio.create_task(capture.run(child_stop)), child_stop)
                    log.info("[%s] capturing", game_id)

                for game_id in active.keys() - wanted:
                    task, child_stop = active.pop(game_id)
                    child_stop.set()
                    task.cancel()
                    log.info("[%s] released", game_id)

                if not active:
                    log.info("no games to capture; next check in %.0fs", args.poll_interval)

                with contextlib.suppress(asyncio.TimeoutError):
                    await asyncio.wait_for(stop.wait(), timeout=args.poll_interval)
        finally:
            log.info("shutting down %d capture(s)", len(active))
            for task, child_stop in active.values():
                child_stop.set()
                task.cancel()
            for task, _ in active.values():
                with contextlib.suppress(asyncio.CancelledError, Exception):
                    await task
            archive.close()


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__,
                                     formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--archive-dir", type=Path, default=Path("archive"),
                        help="where to write captured data (default: ./archive)")
    parser.add_argument("--poll-interval", type=float, default=60.0,
                        help="seconds between schedule polls (default: 60)")
    parser.add_argument("--snapshot-interval", type=float, default=120.0,
                        help="seconds between REST boxscore snapshots per game (default: 120)")
    parser.add_argument("--game", action="append", metavar="ID",
                        help="capture this game id regardless of status; repeatable")
    parser.add_argument("--all", action="store_true",
                        help="capture every game on the schedule")
    parser.add_argument("--base-url", metavar="URL",
                        help="feed to record instead of the real one (side-by-side only); "
                             "the websocket URL is derived from it unless --ws-url says otherwise")
    parser.add_argument("--ws-url", metavar="URL",
                        help="websocket endpoint, when it is not <base-url>/v1/ws")
    parser.add_argument("-v", "--verbose", action="store_true")
    args = parser.parse_args()

    global BASE, WS_BASE
    if args.base_url:
        # With no scheme there is nothing to turn into ws:// either, and the run
        # fails later, mid-connect, looking like a feed problem.
        if not args.base_url.startswith(("http://", "https://")):
            parser.error("--base-url needs a scheme, e.g. http://127.0.0.1:8799")
        BASE = args.base_url.rstrip("/")
        WS_BASE = BASE.replace("https://", "wss://").replace("http://", "ws://") + "/v1/ws"
    if args.ws_url:
        WS_BASE = args.ws_url.rstrip("/")

    logging.basicConfig(
        level=logging.DEBUG if args.verbose else logging.INFO,
        format="%(asctime)s %(levelname)-7s %(message)s",
        datefmt="%H:%M:%S",
    )

    stop = asyncio.Event()
    loop = asyncio.new_event_loop()
    asyncio.set_event_loop(loop)
    for sig in (signal.SIGINT, signal.SIGTERM):
        with contextlib.suppress(NotImplementedError):
            loop.add_signal_handler(sig, stop.set)

    with single_instance(args.archive_dir):
        try:
            loop.run_until_complete(supervise(args, stop))
        finally:
            loop.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
