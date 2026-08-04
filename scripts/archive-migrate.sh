#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# archive-migrate: move Homelab's Archive into the canonical bucket, once
#
# WHY THIS EXISTS
#   Everything captured from the WPBL's inaugural game on 2026-08-01 onward
#   lives in one directory on one desktop. ADR-0003 inverts that: the Spaces
#   bucket becomes the canonical Archive and every machine holding a copy —
#   including this one — holds a copy. This script is the inversion's first
#   half, and it runs once. The second half is scripts/archive-pull.sh.
#
#   Nothing local is moved, renamed or deleted. capture.py keeps writing to the
#   same directory while this runs and after it, until #46 retires it.
#
# IT FREEZES THE SOURCE FIRST, AND THAT IS THE WHOLE TRICK
#   capture.py writes a schedule snapshot every 60 seconds and appends to a live
#   game's frame log continuously. A full copy-then-verify of ~500 MB takes
#   about that long, so verifying against the live directory is a race the
#   script cannot win: every pass finds objects that did not exist when the pass
#   began. Copying to a snapshot directory first makes the source immutable, so
#   "verified" means something exact — *the Archive as it stood at the moment
#   the snapshot was taken* is in the bucket, checksum for checksum.
#
#   Objects captured after that moment stay on Homelab and are not lost: they
#   are carried up by capture's own sync once .NET capture is the recorder on
#   duty, and by a final run of this script at cutover (#46). Re-running is
#   cheap and safe — `rclone copy` transfers only what is missing.
#
# VERIFICATION IS THE POINT
#   `rclone check --one-way --checksum` compares every object against the bucket
#   by MD5, not by size or timestamp. Objects are uploaded single-part (see
#   --s3-upload-cutoff below), so a Spaces ETag is a plain MD5 and the
#   comparison is a real one rather than a structural one.
#
# USAGE
#   ./scripts/archive-migrate.sh              # freeze, copy, verify
#   DRY_RUN=1 ./scripts/archive-migrate.sh    # report what would transfer
#   KEEP_SNAPSHOT=1 ./scripts/archive-migrate.sh
#   ARCHIVE_DIR=... ./scripts/archive-migrate.sh
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_NAME=archive-migrate
# shellcheck source=archive-lib.sh
source "$(dirname "${BASH_SOURCE[0]}")/archive-lib.sh"

_DRY_RUN="${DRY_RUN:-0}"   # preserved across `set -a; source .env`
load_env
DRY_RUN="$_DRY_RUN"        # .env must not be able to turn a dry run into a real one

SRC="${ARCHIVE_DIR:-$REPO_ROOT/archive}"
# /var/tmp, not /tmp: disk-backed on every distribution that still ships a tmpfs
# /tmp, and this is half a gigabyte.
SNAPSHOT="${ARCHIVE_MIGRATION_SNAPSHOT:-/var/tmp/wpbl-archive-migration}"

command -v rclone >/dev/null || fail "rclone not found — sudo apt-get install rclone"
[ -d "$SRC" ] || fail "no archive directory at $SRC"

# The read-write key. This is the one script on Homelab that writes to the
# bucket; everything else here reads.
archive_remote CAPTURE
DEST="spaces:$ARCHIVE_BUCKET"

# --- Freeze -----------------------------------------------------------------
log "freezing $SRC -> $SNAPSHOT"
mkdir -p "$SNAPSHOT" || fail "cannot create the snapshot directory $SNAPSHOT"
rclone copy "$SRC" "$SNAPSHOT" "${ARCHIVE_RCLONE_ARGS[@]}" "${ARCHIVE_FILTERS[@]}" \
    || fail "could not snapshot the working copy"

if [ "${KEEP_SNAPSHOT:-0}" != "1" ]; then
    trap 'rm -rf "$SNAPSHOT"' EXIT
fi

frozen=$(object_count "$SNAPSHOT" "${ARCHIVE_FILTERS[@]}")
[ -n "$frozen" ] || fail "could not count the frozen snapshot at $SNAPSHOT"
log "frozen: $frozen objects, as of $(date '+%Y-%m-%d %H:%M:%S %Z')"

# --- Copy up ----------------------------------------------------------------
ARGS=(
    "${ARCHIVE_RCLONE_ARGS[@]}"
    "${ARCHIVE_FILTERS[@]}"
    # Keep every object a single-part upload, so its ETag stays an MD5 and
    # `rclone check` can compare hashes without downloading the bucket back.
    # The largest object today is a 19 MB frame log; the ceiling is S3's 5 GB
    # single-PUT limit, and a frame log approaching that has other problems.
    --s3-upload-cutoff 4G
)
LABEL=""
if [ "$DRY_RUN" = "1" ]; then
    ARGS+=(--dry-run)
    LABEL=" (dry run)"
fi

log "copying the snapshot -> $DEST$LABEL"
rclone copy "$SNAPSHOT" "$DEST" "${ARGS[@]}" || fail "rclone copy failed"

if [ "$DRY_RUN" = "1" ]; then
    log "dry run: nothing transferred, nothing verified"
    exit 0
fi

# --- Verify -----------------------------------------------------------------
# One-way: what is claimed is that the bucket holds every frozen object, not
# that the two sides are identical — the bucket legitimately holds more than
# this machine the moment the droplet's capture starts writing to it.
OUT="$(mktemp)"
if [ "${KEEP_SNAPSHOT:-0}" != "1" ]; then
    trap 'rm -rf "$SNAPSHOT"; rm -f "$OUT"' EXIT
else
    trap 'rm -f "$OUT"' EXIT
fi

if ! rclone check "$SNAPSHOT" "$DEST" --one-way --checksum \
        "${ARCHIVE_FILTERS[@]}" --fast-list >"$OUT" 2>&1; then
    log "differences outstanding after the copy:"
    grep -E '(ERROR|NOTICE)' "$OUT" | head -50 >&2 || true
    fail "verification failed — the bucket does not hold every frozen object"
fi

matched=$(grep -oE '[0-9]+ matching files' "$OUT" | head -1 | cut -d' ' -f1 || true)
log "verified: ${matched:-?} of $frozen frozen objects match the bucket by checksum"
log "the bucket now holds $(object_count "$DEST") objects"

[ "${matched:-0}" -eq "$frozen" ] \
    || fail "checked $matched objects but froze $frozen — the verification did not cover the snapshot"

log "done"
