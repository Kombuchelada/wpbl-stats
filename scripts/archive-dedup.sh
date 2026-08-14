#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# archive-dedup: delete the byte-identical consecutive repeats already in the
# bucket, once
#
# WHY THIS EXISTS
#   Capture stopped filing a snapshot byte-identical to the one before it in
#   the same series on 2026-08-14 (#57, ADR-0003's amendment). This is the
#   other half: the same rule applied backwards, to everything filed before
#   that. Measured on 2026-08-12, `rest/games` was polled 1,439 times and
#   changed six times — 1,433 objects that say only that a poll happened.
#
#   Object count is the constraint, not bytes: the nightly `rclone check
#   --checksum` in archive-pull.sh is seek-bound per object, and 1/min is
#   ~525k objects/yr from the schedule alone.
#
# WHY THIS IS SAFE AGAINST AN APPEND-ONLY ARCHIVE
#   ADR-0003's append-only stance is about never losing what the provider
#   said. Nothing here does:
#
#   * Only *consecutive byte-identical* objects are deleted, and the FIRST of
#     each run is kept — the moment the content first appeared, which is what
#     forward dedup now produces. A, B, A keeps all three: comparison is
#     against the immediate predecessor, never against a set.
#   * Every deleted object's bytes are still in the bucket, under the key that
#     starts its run. Nothing distinct is deleted, so no state the provider
#     ever served stops being readable.
#   * Ingest is replayable by definition and newer-wins over the same keys, so
#     a replay after this reaches the same Postgres state as one before it: a
#     repeat rewrote a game's rows with the values they already held.
#   * Homelab's second copy pulls with `copy`, not `sync` (archive-pull.sh),
#     so it keeps its copies of anything deleted here regardless. That is the
#     harmless direction of drift, and it is deliberate.
#
#   What is lost is the ability to date a poll that changed nothing. That was
#   never worth an object, and capture's log records it.
#
# DO NOT RUN THIS WHILE THE NIGHTLY PULL IS MID-FLIGHT
#   archive-pull.sh (04:30) lists the bucket, copies what is missing, and then
#   verifies by checksum against a listing it took itself. Deleting objects
#   underneath it turns that verification into a report of missing files — a
#   failed pull and a paged switch over something that is fine. This script
#   takes archive-pull.sh's own lock and refuses if the pull holds it; run it
#   at an hour that is nowhere near 04:30 anyway.
#
# WHICH CREDENTIAL
#   A dry run reads and lists only, so the read-only Homelab key covers it
#   (HOMELAB_SPACES_* — issued by terraform/spaces.tf, in Homelab's .env via
#   scripts/tf-sync.sh). Deleting needs the read-write capture key
#   (CAPTURE_SPACES_*, same .env, the one archive-migrate.sh uses); the
#   read-only keys cannot delete and will 403 if pointed at it.
#
# USAGE
#   ./scripts/archive-dedup.sh              # dry run: per-series counts only
#   EXECUTE=1 ./scripts/archive-dedup.sh    # actually delete
#   SELF_TEST=1 ./scripts/archive-dedup.sh  # exercise the run detection, no bucket
#   ARCHIVE_DEDUP_PREFIX=rest/games/ ./scripts/archive-dedup.sh   # one series
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_NAME=archive-dedup
# shellcheck source=archive-lib.sh
source "$(dirname "${BASH_SOURCE[0]}")/archive-lib.sh"

# Runs of identical consecutive objects, one series at a time. The listing
# arrives sorted, so a series' objects are adjacent and in capture order — keys
# are lexicographic and oldest-to-newest (ADR-0003), which is the whole reason
# "consecutive" can be read off a listing at all.
#
# Input:  <key>|<md5>  per line, sorted by key.
# Output: `DELETE <key>` for each object to remove, then `SERIES <name> <kept>
#         <deleted>` per series.
#
# A hash of "" or "ERROR" — rclone lsf says both, for an object whose hash it
# could not get and one it could not read — never matches anything, so an object
# whose bytes are not established is always kept. Two unreadable objects in a
# row are not evidence that they are the same object.
RUN_DETECT_AWK='
BEGIN { FS = "|" }
{
    key = $1; hash = $2
    if (hash == "ERROR") hash = ""
    slash = key; sub(/\/[^\/]*$/, "", slash)
    if (slash != series) {
        if (series != "") printf "SERIES %s %d %d\n", series, kept, deleted
        series = slash; previous = ""; kept = 0; deleted = 0
    }
    if (hash != "" && hash == previous) { deleted++; printf "DELETE %s\n", key }
    else { kept++; previous = hash }
}
END { if (series != "") printf "SERIES %s %d %d\n", series, kept, deleted }
'

# --- Self-test --------------------------------------------------------------
# The one piece of logic here that can be wrong in a way that costs data, run
# against a listing rather than a bucket. No credentials, nothing touched.
if [ "${SELF_TEST:-0}" = "1" ]; then
    actual=$(printf '%s\n' \
        'rest/games/01.json|aaa' \
        'rest/games/02.json|aaa' \
        'rest/games/03.json|bbb' \
        'rest/games/04.json|aaa' \
        'rest/games/05.json|aaa' \
        'rest/games/06.json|' \
        'rest/games/07.json|ERROR' \
        'rest/boxscore/g1/01.json|ccc' \
        'rest/boxscore/g1/02.json|ccc' \
        | LC_ALL=C sort | awk "$RUN_DETECT_AWK")
    expected='DELETE rest/boxscore/g1/02.json
SERIES rest/boxscore/g1 1 1
DELETE rest/games/02.json
DELETE rest/games/05.json
SERIES rest/games 5 2'
    if [ "$actual" = "$expected" ]; then
        # A,A,B,A,A keeps 1, 3, 4 — the first of each run, and the returning body
        # again. Objects with no usable hash are kept, and each series starts afresh.
        log "self-test passed"
        exit 0
    fi
    printf '%s\n--- expected ---\n%s\n' "$actual" "$expected" >&2
    fail "self-test failed: the run detection does not do what this script says it does"
fi

# --- Setup ------------------------------------------------------------------
# Before load_env, exactly as archive-pull.sh reads it before its own: the two
# have to name the same file to exclude each other, and a value that reached one
# of them from .env but not the other would leave both running happily on
# different inodes.
LOCKFILE="${ARCHIVE_PULL_LOCKFILE:-/tmp/wpbl-archive-pull.lock}"

load_env EXECUTE ARCHIVE_DEDUP_PREFIX ARCHIVE_DEDUP_SPOT_CHECKS
EXECUTE="${EXECUTE:-0}"
PREFIX="${ARCHIVE_DEDUP_PREFIX:-rest/}"
SPOT_CHECKS="${ARCHIVE_DEDUP_SPOT_CHECKS:-3}"

case "$PREFIX" in
    rest/*) ;;
    # `ws/` frame logs are appended to and re-uploaded whole, so consecutive
    # objects there are versions of one key rather than a series (#47 handles
    # those, in terraform); `wp/` is a daily capture with nothing to save.
    *) fail "this only ever runs under rest/ — refusing the prefix '$PREFIX'" ;;
esac

command -v rclone >/dev/null || fail "rclone not found — sudo apt-get install rclone"

# The pull's own lock, so the two cannot overlap on Homelab.
exec 9>"$LOCKFILE" || fail "cannot open the lock file $LOCKFILE"
/usr/bin/flock -n 9 || fail "the nightly pull is running (holds $LOCKFILE) — wait for it"

if [ "$EXECUTE" = "1" ]; then
    use_spaces_key CAPTURE
else
    use_spaces_key HOMELAB
fi
REMOTE="spaces:$ARCHIVE_BUCKET"

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
LISTING="$WORK/listing"
PLAN="$WORK/plan"
DELETIONS="$WORK/deletions"

# --- List -------------------------------------------------------------------
# Hashes come from the listing rather than from downloading 2 GB: on Spaces an
# object's ETag is its MD5, and rclone reports it as one only when it is a
# plain single-part ETag. A multipart ETag (the ones carrying `-<parts>`) is a
# hash of hashes and is not comparable, so rclone leaves the field empty and the
# fallback below fills it in by actually reading the object.
log "listing $REMOTE/$PREFIX"
rclone lsf "$REMOTE/${PREFIX%/}" --recursive --files-only --format "ph" \
    --separator "|" --hash md5 --fast-list \
    | sed "s|^|${PREFIX%/}/|" | LC_ALL=C sort >"$LISTING" \
    || fail "could not list $REMOTE/$PREFIX"

total=$(wc -l <"$LISTING")
[ "$total" -gt 0 ] || fail "no objects under $PREFIX — is ARCHIVE_BUCKET right?"
log "$total object(s) under $PREFIX"

# --- Fill in what the listing could not hash --------------------------------
UNHASHED='\|(ERROR)?$'
unhashed=$(grep -cE "$UNHASHED" "$LISTING" || true)
if [ "${unhashed:-0}" -gt 0 ]; then
    log "$unhashed object(s) have no usable ETag — hashing those by reading them"
    while IFS='|' read -r key _; do
        hash=$(rclone cat "$REMOTE/$key" | md5sum | cut -d' ' -f1) \
            || fail "could not read $key to hash it"
        printf '%s|%s\n' "$key" "$hash"
    done < <(grep -E "$UNHASHED" "$LISTING") >"$WORK/rehashed"
    grep -vE "$UNHASHED" "$LISTING" >"$WORK/hashed" || true
    cat "$WORK/hashed" "$WORK/rehashed" | LC_ALL=C sort >"$LISTING.filled"
    mv "$LISTING.filled" "$LISTING"
fi

# --- Verify the assumption the listing rests on -----------------------------
# "The ETag is the MD5" is the claim this whole script is built on, and it is
# the provider's to break. Spot-check it against the bytes before deleting
# anything on the strength of it.
if [ "$SPOT_CHECKS" -gt 0 ]; then
    step=$(( total / SPOT_CHECKS ))
    [ "$step" -gt 0 ] || step=1
    checked=0
    while IFS='|' read -r key listed; do
        [ -n "$listed" ] || continue
        computed=$(rclone cat "$REMOTE/$key" | md5sum | cut -d' ' -f1) \
            || fail "could not read $key for the spot check"
        [ "$computed" = "$listed" ] \
            || fail "$key: the listing says $listed, the bytes hash to $computed — do not trust this listing"
        checked=$((checked + 1))
    # `step <= 1` covers a listing smaller than the number of checks asked for:
    # `NR % 1 == 1` is never true, and a spot check that silently checked nothing
    # is worse than not having one.
    done < <(awk -v step="$step" 'step <= 1 || NR % step == 1' "$LISTING" | head -n "$SPOT_CHECKS")
    [ "$checked" -gt 0 ] || fail "the spot check verified nothing — refusing to trust the listing"
    log "spot-checked $checked object(s): listed hash matches the bytes"
fi

# --- Decide -----------------------------------------------------------------
awk "$RUN_DETECT_AWK" "$LISTING" >"$PLAN"
grep '^DELETE ' "$PLAN" | cut -d' ' -f2- >"$DELETIONS" || true

deletions=$(wc -l <"$DELETIONS")
kept=$((total - deletions))

log "per series (kept / deleted):"
while read -r _ series series_kept series_deleted; do
    printf '  %-40s %8d / %8d\n' "$series" "$series_kept" "$series_deleted"
done < <(grep '^SERIES ' "$PLAN")
log "total: $kept kept, $deletions deleted, of $total"

if [ "$deletions" -eq 0 ]; then
    log "nothing to do"
    exit 0
fi

# --- Delete -----------------------------------------------------------------
if [ "$EXECUTE" != "1" ]; then
    log "dry run: nothing deleted. Re-run with EXECUTE=1 to delete the $deletions repeat(s)."
    exit 0
fi

# The `--files-from` list is the only thing standing between this call and every
# object under the remote, and until this point in the script that call has never
# run. So it runs once as a dry run and has to name exactly the objects planned:
# a typo in the flag, or an rclone that ignored it, shows up as a wrong count
# here rather than as a deletion. The seven-day noncurrent window is a backstop,
# not a check.
log "checking what the deletion would touch"
planned=$(rclone delete "$REMOTE" --files-from "$DELETIONS" --dry-run 2>&1 \
    | grep -c "Skipped delete" || true)
[ "${planned:-0}" -eq "$deletions" ] \
    || fail "the dry run would delete $planned object(s), not the $deletions planned — not proceeding"

log "deleting $deletions object(s) from $REMOTE"
rclone delete "$REMOTE" --files-from "$DELETIONS" "${ARCHIVE_RCLONE_ARGS[@]}" \
    || fail "rclone delete failed — re-run to pick up where it stopped"

# The bucket is versioned, so this deleted nothing: each object is now a
# noncurrent version behind a delete marker, and both are reaped by the
# `expire-rest-noncurrent` lifecycle rule in terraform/spaces.tf. That week is
# the rollback window for this script.
log "done — the deleted objects become noncurrent versions and expire in 7 days"
