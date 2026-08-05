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
#   began. Copying the directory aside first — a frozen copy — makes the source
#   immutable, so "verified" means something exact: *the Archive as it stood at
#   the moment it was frozen* is in the bucket, checksum for checksum.
#
#   Objects captured after that moment stay on Homelab and are not lost: they
#   are carried up by capture's own sync once .NET capture is the recorder on
#   duty, and by a final run of this script at cutover (#46). Re-running is
#   cheap and safe — `rclone copy` transfers only what is missing.
#
#   BOTH OF THOSE RUNS HAVE HAPPENED. The cutover run was 2026-08-05: it verified
#   5,123 of 5,123 frozen objects against the bucket by checksum, after which the
#   bucket held 5,246. The droplet's capture has been the writer since, so this
#   script no longer has a routine job — what remains is the bucket-loss path in
#   deploy/RECOVERY.md, where it pushes Homelab's copy back up.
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
#   KEEP_FROZEN_COPY=1 ./scripts/archive-migrate.sh
#   ARCHIVE_DIR=... ./scripts/archive-migrate.sh
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_NAME=archive-migrate
# shellcheck source=archive-lib.sh
source "$(dirname "${BASH_SOURCE[0]}")/archive-lib.sh"

load_env DRY_RUN ARCHIVE_DIR ARCHIVE_MIGRATION_FROZEN_COPY KEEP_FROZEN_COPY
DRY_RUN="${DRY_RUN:-0}"

SRC="${ARCHIVE_DIR:-$REPO_ROOT/archive}"
# /var/tmp, not /tmp: disk-backed on every distribution that still ships a tmpfs
# /tmp, and this is half a gigabyte. Called a frozen copy rather than a snapshot
# because a Snapshot in this project is one captured response (CONTEXT.md), and
# this is a whole directory held still.
FROZEN="${ARCHIVE_MIGRATION_FROZEN_COPY:-/var/tmp/wpbl-archive-frozen}"

command -v rclone >/dev/null || fail "rclone not found — sudo apt-get install rclone"
[ -d "$SRC" ] || fail "no archive directory at $SRC"

# The read-write key. This is the one script on Homelab that writes to the
# bucket; everything else here reads.
use_spaces_key CAPTURE
DEST="spaces:$ARCHIVE_BUCKET"

OUT="$(mktemp)"
# One trap, set once, so there is no window in which a failure leaves either the
# scratch file or half a gigabyte of frozen copy behind. The frozen copy is
# regenerable from the working copy in seconds, so keeping it after a failure
# buys nothing that KEEP_FROZEN_COPY=1 does not.
cleanup() {
    rm -f "$OUT"
    [ "${KEEP_FROZEN_COPY:-0}" = "1" ] || rm -rf "$FROZEN"
}
trap cleanup EXIT

# --- Freeze -----------------------------------------------------------------
log "freezing $SRC -> $FROZEN"
mkdir -p "$FROZEN" || fail "cannot create the frozen-copy directory $FROZEN"
rclone copy "$SRC" "$FROZEN" "${ARCHIVE_RCLONE_ARGS[@]}" "${ARCHIVE_FILTERS[@]}" \
    || fail "could not freeze the working copy"

frozen=$(object_count "$FROZEN" "${ARCHIVE_FILTERS[@]}")
[ -n "$frozen" ] || fail "could not count the frozen copy at $FROZEN"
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

log "copying the frozen copy -> $DEST$LABEL"
rclone copy "$FROZEN" "$DEST" "${ARGS[@]}" || fail "rclone copy failed"

if [ "$DRY_RUN" = "1" ]; then
    log "dry run: nothing transferred, nothing verified"
    exit 0
fi

# --- Verify -----------------------------------------------------------------
verify_holds "$FROZEN" "$DEST" "$OUT" \
    || fail "verification failed — the bucket does not hold every frozen object"

matched=$(grep -oE '[0-9]+ matching files' "$OUT" | head -1 | cut -d' ' -f1 || true)
log "verified: ${matched:-?} of $frozen frozen objects match the bucket by checksum"
log "the bucket now holds $(object_count "$DEST") objects"

[ "${matched:-0}" -eq "$frozen" ] \
    || fail "checked $matched objects but froze $frozen — the verification did not cover the frozen copy"

log "done"
