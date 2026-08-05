#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# capture-side-by-side: run both recorders against the same replayed traffic
# and diff what they archived
#
# WHY THIS EXISTS
#   The .NET capture service replaces tools/capture.py, and the only claim worth
#   making about that port is "it lost nothing" — a claim about bytes
#   (ADR-0003). This is the apparatus that checks it, and it is a command rather
#   than an afternoon's inspection because it has to be re-runnable: once here
#   on replayed traffic, and again on real game days (#52), by someone who was
#   not here the first time.
#
#   Replayed traffic, not the live feed, for the part that can be settled today:
#   two recorders pointed at the real provider see different bytes at different
#   moments, so every diff would be noise. One replay server serving both means
#   a difference is a difference in the recorders. What replay cannot settle is
#   a real game's timing, drops and late corrections — that is #52's job, and it
#   uses tools/archive-diff.py directly on two archives recorded apart (see
#   below).
#
# WHAT IT PROVES, AND WHY BOTH DIRECTIONS
#   A diff tool that says "identical" is worthless until it has been seen to say
#   anything else: an empty diff is equally the signature of a tool comparing
#   nothing. So this runs twice — once on what the two recorders actually wrote,
#   which must agree, and once against a copy with one frame removed, which must
#   not. Neither result alone is evidence.
#
# --all ON BOTH SIDES
#   The two implementations disagree about *which* games to capture (api-recon
#   quirk 16), so in default mode a diff mixes a selection difference with a
#   recording difference. --all / Capture:CaptureAll takes selection out of the
#   comparison entirely. Never do this in production: it holds a socket on games
#   that finished days ago, and those look exactly like healthy quiet ones to
#   the dead-man's switch.
#
# IT DOES NOT RUN AGAINST THE LIVE FEED
#   Deliberately: a live comparison is #52's, and its shape is different — the
#   two recorders run on *different machines*, `capture.py` on Homelab and the
#   capture service on the droplet, and their archives are diffed afterwards
#   (docs/capture-side-by-side.md). Two live recorders started from one script
#   on one box would double the load on the league's feed and would not be the
#   experiment #52 asks for, so the flag that would invite it does not exist.
#
# USAGE
#   ./scripts/capture-side-by-side.sh                  # replayed traffic, ~30s
#   ./scripts/capture-side-by-side.sh --seconds 120    # record for longer
#   ./scripts/capture-side-by-side.sh --keep           # leave the archives behind
#   ./scripts/capture-side-by-side.sh --work-dir DIR   # record into DIR, and keep it
#
#   To compare two archives that already exist — the day after a live run, or a
#   pair pulled out of the bucket:
#     python3 tools/archive-diff.py <a> <b>
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_NAME=side-by-side
# shellcheck source=archive-lib.sh
source "$(dirname "${BASH_SOURCE[0]}")/archive-lib.sh"

REPO_DIR="$REPO_ROOT"
SECONDS_TO_RECORD=30
KEEP=0
PORT="${PORT:-8799}"
SCHEDULE="$REPO_DIR/tests/WpblStats.Tests/Fixtures/presto-schedule-live.json"
FRAMES="$REPO_DIR/tests/WpblStats.Tests/Fixtures/presto-ws-frames.jsonl"
ARCHIVE="$REPO_DIR/archive"

while [ $# -gt 0 ]; do
    case "$1" in
        --seconds) SECONDS_TO_RECORD="${2:?--seconds needs a value}"; shift 2 ;;
        --keep) KEEP=1; shift ;;
        # A directory the caller named is a directory the caller keeps: this
        # script's cleanup deletes what it created and nothing else.
        --work-dir) WORK="${2:?--work-dir needs a value}"; KEEP=1; shift 2 ;;
        # The header block, however long it grows, and nothing past it.
        -h|--help) awk 'NR==1 {next} /^#/ {print; next} {exit}' "${BASH_SOURCE[0]}"; exit 0 ;;
        *) fail "unknown argument: $1" ;;
    esac
done

command -v python3 >/dev/null || fail "python3 is not on PATH"
command -v dotnet >/dev/null || fail "dotnet is not on PATH"
python3 -c 'import aiohttp, websockets' 2>/dev/null \
    || fail "capture.py needs aiohttp and websockets: pip install aiohttp websockets"

WORK="${WORK:-$(mktemp -d -t wpbl-side-by-side-XXXXXX)}"
mkdir -p "$WORK"
PY_ARCHIVE="$WORK/capture.py"
NET_ARCHIVE="$WORK/dotnet"
log "workspace $WORK"

PIDS=()
cleanup() {
    # SIGTERM, not SIGKILL: both recorders write a `close` line on the way out,
    # and a run that skipped it would be diffing two half-finished logs.
    for pid in "${PIDS[@]:-}"; do
        [ -n "$pid" ] && kill -TERM "$pid" 2>/dev/null || true
    done
    for pid in "${PIDS[@]:-}"; do
        [ -n "$pid" ] && wait "$pid" 2>/dev/null || true
    done
    if [ "$KEEP" = 0 ]; then
        rm -rf "$WORK"
    else
        log "archives left in $WORK"
    fi
}
trap cleanup EXIT

# --- The feed both recorders read ------------------------------------------
BASE_URL="http://127.0.0.1:$PORT"
WS_URL="ws://127.0.0.1:$PORT/v1/ws"
log "starting the replay server on $BASE_URL"
python3 "$REPO_DIR/tools/replay-presto.py" --port "$PORT" \
    --schedule "$SCHEDULE" --frames "$FRAMES" --archive "$ARCHIVE" \
    > "$WORK/replay.log" 2>&1 &
PIDS+=($!)

for _ in $(seq 50); do
    curl -fsS "$BASE_URL/v1/games" -o /dev/null 2>/dev/null && break
    sleep 0.2
done
curl -fsS "$BASE_URL/v1/games" -o /dev/null 2>/dev/null \
    || { cat "$WORK/replay.log"; fail "the replay server never answered on $BASE_URL"; }

# --- Recorder one: capture.py ----------------------------------------------
log "starting capture.py"
python3 "$REPO_DIR/tools/capture.py" --all --base-url "$BASE_URL" --ws-url "$WS_URL" \
    --archive-dir "$PY_ARCHIVE" --poll-interval 2 --snapshot-interval 2 \
    > "$WORK/capture.py.log" 2>&1 &
PIDS+=($!)

# --- Recorder two: the .NET service ----------------------------------------
# Built and run as its own binary rather than through `dotnet run`, which does
# not reliably pass a signal on to the app it started — and a capture that never
# sees SIGTERM never writes its closing line.
log "building the capture service"
dotnet build "$REPO_DIR/src/WpblStats.Capture" -c Release -o "$WORK/bin" --nologo -v quiet \
    || fail "the capture service did not build"

log "starting the capture service"
Capture__BaseUrl="$BASE_URL" \
Capture__WebSocketUrl="$WS_URL" \
Capture__WorkingCopy="$NET_ARCHIVE" \
Capture__CaptureAll=true \
Capture__PollSeconds=2 \
Capture__SnapshotSeconds=2 \
Capture__SyncSeconds=2 \
Capture__LiveSyncSeconds=5 \
Archive__Store=filesystem \
Archive__Root="$WORK/bucket" \
    dotnet "$WORK/bin/WpblStats.Capture.dll" > "$WORK/dotnet.log" 2>&1 &
PIDS+=($!)

log "recording for ${SECONDS_TO_RECORD}s"
sleep "$SECONDS_TO_RECORD"

log "stopping both recorders"
for pid in "${PIDS[@]}"; do kill -TERM "$pid" 2>/dev/null || true; done
for pid in "${PIDS[@]}"; do wait "$pid" 2>/dev/null || true; done
PIDS=()

[ -d "$PY_ARCHIVE/ws" ] || { cat "$WORK/capture.py.log"; fail "capture.py archived no frames"; }
[ -d "$NET_ARCHIVE/ws" ] || { cat "$WORK/dotnet.log"; fail "the capture service archived no frames"; }

# --- The diff, both directions ---------------------------------------------
status=0

log "diffing the two archives — expecting agreement"
python3 "$REPO_DIR/tools/archive-diff.py" "$NET_ARCHIVE" "$PY_ARCHIVE" || status=1
[ "$status" = 0 ] || log "FAILED: the two recorders disagree about what the provider sent"

log "seeding one dropped frame — expecting the diff to flag it"
SEEDED="$WORK/capture.py-with-a-frame-missing"
rm -rf "$SEEDED"
cp -r "$PY_ARCHIVE" "$SEEDED"
seeded_log="$(find "$SEEDED/ws" -name '*.jsonl' | sort | head -1)"
[ -n "$seeded_log" ] || fail "no frame log to seed a difference into"
# Removing a frame is the failure this whole exercise is about: the port having
# quietly not recorded something. Not a corrupted byte, which any comparison
# would catch — the one that a comparison of file *counts* would sail past.
python3 - "$seeded_log" <<'PY'
import json, sys
path = sys.argv[1]
lines = [l for l in open(path, encoding="utf-8").read().splitlines() if l]
frames = [i for i, l in enumerate(lines) if json.loads(l).get("kind") == "frame"]
if not frames:
    raise SystemExit("no frame lines in " + path)
del lines[frames[len(frames) // 2]]
open(path, "w", encoding="utf-8").write("\n".join(lines) + "\n")
PY

if python3 "$REPO_DIR/tools/archive-diff.py" "$NET_ARCHIVE" "$SEEDED" > "$WORK/seeded.diff" 2>&1; then
    cat "$WORK/seeded.diff"
    log "FAILED: the diff called a missing frame identical — it is not comparing anything"
    status=1
else
    sed -n '1,12p' "$WORK/seeded.diff"
    log "the seeded difference was flagged"
fi

if [ "$status" = 0 ]; then
    log "PASS: the two recorders agree, and the diff can tell when they do not"
else
    KEEP=1
    log "the archives are kept at $WORK for inspection"
fi
exit "$status"
