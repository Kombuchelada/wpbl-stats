#!/usr/bin/env python3
"""Replay recorded Presto traffic to whoever connects, byte for byte.

The side-by-side (issue #45) has to answer "do the two recorders write the same
thing?", and it cannot answer that against the live feed: the two processes would
see different bytes at different moments and every diff would be noise. So both
are pointed at this instead — one server, replaying the same recording to each of
them, so any difference in what they archive is a difference in the recorders.

What it serves:

    GET /v1/games                       a schedule snapshot, verbatim
    GET /v1/games/<id>/boxscore         the newest boxscore snapshot for that game
                                        from the real archive, verbatim
    GET  /v1/ws?channels=...            every recorded frame, in order, then the
                                        socket is held open like a quiet game

Nothing here re-serializes: bodies are read as bytes and written as bytes, and a
frame goes back on the wire as the exact text the archive holds for it. Anything
this server changed would show up as a difference the recorders are blamed for.

Usage:
    python3 tools/replay-presto.py --port 8799 \
        --schedule tests/WpblStats.Tests/Fixtures/presto-schedule-live.json \
        --frames tests/WpblStats.Tests/Fixtures/presto-ws-frames.jsonl \
        --archive archive
"""

from __future__ import annotations

import argparse
import asyncio
import json
import logging
import sys
from pathlib import Path

from aiohttp import WSMsgType, web

log = logging.getLogger("replay")


def recorded_frames(path: Path) -> list[tuple[bytes, bool]]:
    """The frames of a captured log, as they arrived: (payload, is_binary)."""
    frames: list[tuple[bytes, bool]] = []
    for line in path.read_text(encoding="utf-8").splitlines():
        if not line:
            continue
        envelope = json.loads(line)
        if envelope.get("kind") != "frame":
            continue
        raw = envelope["raw"]
        if envelope.get("binary"):
            frames.append((bytes.fromhex(raw), True))
        else:
            frames.append((raw.encode("utf-8"), False))
    return frames


def newest_boxscore(archive_dir: Path, game_id: str) -> bytes | None:
    """The most recent boxscore the real archive holds for a game."""
    directory = archive_dir / "rest" / "boxscore" / game_id
    snapshots = sorted(directory.glob("*.json")) if directory.is_dir() else []
    return snapshots[-1].read_bytes() if snapshots else None


class Replay:
    def __init__(self, schedule: bytes, frames: list[tuple[bytes, bool]], archive_dir: Path):
        self.schedule = schedule
        self.frames = frames
        self.archive_dir = archive_dir
        self.connections = 0

    async def games(self, request: web.Request) -> web.Response:
        return web.Response(body=self.schedule, content_type="application/json")

    async def boxscore(self, request: web.Request) -> web.Response:
        body = newest_boxscore(self.archive_dir, request.match_info["game_id"])
        if body is None:
            raise web.HTTPNotFound()
        return web.Response(body=body, content_type="application/json")

    async def websocket(self, request: web.Request) -> web.WebSocketResponse:
        socket = web.WebSocketResponse(max_msg_size=0)
        await socket.prepare(request)
        self.connections += 1
        channels = request.query.get("channels", "")
        log.info("connection %d subscribed to %s", self.connections, channels)

        for payload, binary in self.frames:
            if binary:
                await socket.send_bytes(payload)
            else:
                # send_str, not send_json: the frame goes back exactly as recorded.
                await socket.send_str(payload.decode("utf-8"))

        # Then behave like a game with nothing happening: open, quiet, and waiting.
        # A recorder that treats that as a drop is telling us something, so the
        # server does not close first and put words in its mouth.
        async for message in socket:
            if message.type in (WSMsgType.CLOSE, WSMsgType.CLOSING, WSMsgType.ERROR):
                break
        log.info("connection closed (%s)", channels)
        return socket


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__,
                                     formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--port", type=int, default=8799)
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--schedule", type=Path, required=True,
                        help="the body to serve for /v1/games, verbatim")
    parser.add_argument("--frames", type=Path, required=True,
                        help="a captured .jsonl frame log to replay")
    parser.add_argument("--archive", type=Path, default=Path("archive"),
                        help="real archive to serve boxscore snapshots from (default: ./archive)")
    args = parser.parse_args()

    logging.basicConfig(level=logging.INFO, format="%(asctime)s replay  %(message)s",
                        datefmt="%H:%M:%S")

    replay = Replay(args.schedule.read_bytes(), recorded_frames(args.frames), args.archive)
    log.info("replaying %d frames on http://%s:%d", len(replay.frames), args.host, args.port)

    app = web.Application()
    app.add_routes([
        web.get("/v1/games", replay.games),
        web.get("/v1/games/{game_id}/boxscore", replay.boxscore),
        web.get("/v1/ws", replay.websocket),
    ])
    try:
        # A short shutdown timeout because the sockets this server holds are meant
        # to be quiet: waiting the default minute for handlers that are, by design,
        # doing nothing would put a minute on the end of every side-by-side run.
        web.run_app(app, host=args.host, port=args.port, print=None, shutdown_timeout=1.0)
    except (KeyboardInterrupt, asyncio.CancelledError):
        pass
    return 0


if __name__ == "__main__":
    sys.exit(main())
