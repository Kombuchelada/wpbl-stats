#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# archive-pull: fetch the canonical Archive down to Homelab's second copy,
# nightly
#
# WHY THIS EXISTS
#   The Spaces bucket is the canonical Archive (ADR-0003) and the droplet holds
#   a working copy, so without this the whole irreplaceable record sits inside
#   one DigitalOcean account. This is the second copy, in a second place, under
#   a second set of credentials.
#
# PULL, NOT PUSH — DO NOT INVERT THIS
#   Homelab fetches; nothing on the droplet sends. That is the entire security
#   argument for this direction: no credential that reaches Homelab exists on
#   the droplet, so a compromise there cannot touch, corrupt, or delete the
#   second copy. It also means the second copy is a strict consumer — nothing
#   upstream can order it to do anything.
#
#   The key this uses (HOMELAB_SPACES_*) is read-only on the bucket and is not
#   the one the droplet's web process holds. Issued by terraform/spaces.tf.
#
#   There was never a push in the other direction to switch off: until the
#   migration (#43) the Archive simply lived on this machine and went nowhere.
#   The sibling `server` repo's backup-archive.sh does push to Spaces nightly,
#   but that is a different Archive ($WPBL_DATA_ROOT/archive, another bucket) and
#   nothing here touches it.
#
# `copy`, NOT `sync` — DO NOT "FIX" THIS EITHER
#   `sync` would replicate upstream deletions into the only other copy of the
#   Archive, at 04:30, unattended. The Archive is append-only, so the only drift
#   `copy` can produce is "Homelab has something the bucket no longer does" —
#   which is the harmless direction, and on the day someone deletes the wrong
#   prefix it is the direction that saves the season. The same argument, and the
#   same warning, as the sibling `server` repo's backup-archive.sh.
#
# THE DEAD-MAN'S SWITCH
#   A second copy that silently stops being fetched is worse than none, because
#   it is believed in. Only a verified run pings success; a failure pings /fail
#   and a night the machine is off pings nothing at all, which is what the
#   switch exists to notice. Set ARCHIVE_PULL_HEALTHCHECK_URL in .env.
#
# IT IS ALSO RUN ON DEMAND, AND THOSE RUNS ARE SILENT ON PURPOSE
#   scripts/quarantine-watch.sh runs this in full before it launches an
#   investigation: the game being investigated quarantined hours after the
#   nightly, so it is the one game the second copy has never held (#148). Those
#   runs are given an empty ARCHIVE_PULL_HEALTHCHECK_URL, so they ping nothing at
#   all — a success ping from an evening pull would keep the switch green through
#   a nightly that had stopped running, which is precisely the failure above.
#   Their output goes to the watcher's journal rather than to pull.log, which
#   stays the nightly's own record: `journalctl --user -u wpbl-quarantine-watch`.
#
# CRON (04:30 daily — after the sibling repo's 02:00/03:30/04:00 jobs and
# before its 05:00 one, and at an hour with no WPBL game in progress):
#   30 4 * * * ~/wpbl-stats/scripts/archive-pull.sh >> $WPBL_DATA_ROOT/backups/wpbl-archive/pull.log 2>&1
#
# USAGE
#   ./scripts/archive-pull.sh
#   DRY_RUN=1 ./scripts/archive-pull.sh    # report what would transfer
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_NAME=archive-pull
# shellcheck source=archive-lib.sh
source "$(dirname "${BASH_SOURCE[0]}")/archive-lib.sh"

LOCKFILE="${ARCHIVE_PULL_LOCKFILE:-/tmp/wpbl-archive-pull.lock}"

# Before the lock, so that failing to get it can still be reported: a night this
# job never starts is precisely what the switch exists to notice.
load_env DRY_RUN ARCHIVE_PULL_DEST ARCHIVE_PULL_HEALTHCHECK_URL
DRY_RUN="${DRY_RUN:-0}"

# Which switch this job reports to. Each unattended job has its own, so "the
# pull stopped running" and "the backup stopped running" are different alerts.
HEARTBEAT_URL="${ARCHIVE_PULL_HEALTHCHECK_URL:-}"
HEARTBEAT_URL_NAME=ARCHIVE_PULL_HEALTHCHECK_URL

# --- Single instance --------------------------------------------------------
# A pull that overruns into the next night must not be joined by a second one
# writing the same files. -n rather than -w: the next night is soon enough.
if [ "${ARCHIVE_PULL_LOCKED:-0}" != "1" ]; then
    export ARCHIVE_PULL_LOCKED=1
    status=0
    /usr/bin/flock -n -E 75 "$LOCKFILE" "$0" "$@" || status=$?
    if [ "$status" -eq 75 ]; then
        heartbeat /fail
        fail "a previous pull is still running (holds $LOCKFILE)"
    fi
    exit "$status"
fi

DEST="${ARCHIVE_PULL_DEST:-$WPBL_DATA_ROOT/backups/wpbl-archive/archive}"

command -v rclone >/dev/null || fail "rclone not found — sudo apt-get install rclone"

use_spaces_key HOMELAB
SRC="spaces:$ARCHIVE_BUCKET"

# From here on, every exit reports: a run that dies on a missing disk is exactly
# the run the switch must hear about, and it would otherwise look like silence
# from a machine that was merely switched off.
OUT="$(mktemp)"
trap 'rc=$?; rm -f "$OUT"; [ "$rc" -eq 0 ] || heartbeat /fail; exit "$rc"' EXIT
heartbeat /start

# Only the leaf is ours to create. `mkdir -p` on the whole path would, with
# $WPBL_DATA_ROOT unmounted, cheerfully build the tree on the root disk and pull half
# a gigabyte into it — and report success, having written the second copy to the
# one disk it is not supposed to be on.
[ -d "$(dirname "$DEST")" ] || fail "$(dirname "$DEST") does not exist — is the disk holding it mounted?"
mkdir -p "$DEST" || fail "cannot create $DEST"

ARGS=("${ARCHIVE_RCLONE_ARGS[@]}" "${ARCHIVE_FILTERS[@]}")
LABEL=""
if [ "$DRY_RUN" = "1" ]; then
    ARGS+=(--dry-run)
    LABEL=" (dry run)"
fi

log "pulling $SRC -> $DEST$LABEL"

# WHAT THIS RUN PROMISES, AND WHY IT IS NOT "EVERYTHING"
#   The bucket is not a still photograph. Capture appends an object a minute,
#   every minute, all season, and a copy-and-verify pass over 5,000-odd objects
#   takes rather longer than a minute. So "Homelab holds everything the bucket
#   holds" is a claim no run can ever verify: by the time the check reads the
#   listing, the bucket has moved on. The first cron run (2026-08-05) spent all
#   three attempts discovering exactly that, each one failing on a `rest/games`
#   object written after the copy began, and pinged /fail on a copy that was in
#   fact perfect.
#
#   So the run promises what it can keep: everything the bucket held *when this
#   run began* is here and matches by checksum. Objects born mid-run are
#   tomorrow's — the Archive is append-only, so leaving them loses nothing and
#   the next pull sweeps them up. The copy below still takes whatever it can
#   get; only the verification is scoped.
#
#   Fixed before the first attempt, not per-attempt: a retry re-verifies the
#   same promise rather than a fresh, later one, which is what lets the loop
#   converge instead of chasing.
RUN_START="$(date -u +%Y-%m-%dT%H:%M:%SZ)"

attempts=3
for attempt in $(seq "$attempts"); do
    # `set -e` would take the whole script down on a failing pipeline before the
    # PIPESTATUS check below could say which attempt failed and why, so the
    # pipeline runs unguarded and its status is read deliberately.
    set +e
    rclone copy "$SRC" "$DEST" "${ARGS[@]}" 2>&1 | tee "$OUT"
    rc=${PIPESTATUS[0]}
    set -e
    [ "$rc" -eq 0 ] || fail "rclone copy failed on attempt $attempt (exit $rc)"

    # A no-op night must be visible as one — the Checks: line is the only
    # evidence between restore drills that this job did anything at all.
    summary="$(grep -E '^(Transferred|Checks|Errors):' "$OUT" | tr '\n' ' ' | tr -s ' ')"
    log "${summary:-no stats emitted by rclone}"

    if [ "$DRY_RUN" = "1" ]; then
        log "dry run: nothing transferred, nothing verified"
        exit 0
    fi

    if verify_holds "$SRC" "$DEST" "$OUT" "$RUN_START"; then
        # A check with nothing in scope passes, silently and instantly: rclone
        # reports "0 differences found" and does not print a matching-files line
        # at all. That is indistinguishable, in the exit code, from a verified
        # copy — so a cutoff that excluded the whole Archive (a clock skewed, a
        # Z dropped, a date format rclone read differently) would verify nothing
        # and then ping success, which is the one thing the dead-man's switch
        # exists to prevent. So the run states what the check actually covered
        # and insists it is a whole-Archive-sized number. Same guard, and the
        # same reason, as archive-migrate.sh's.
        #
        # WHY THIS IS `-ge` AND NOT `-eq`, AND WHY THE ORDER OF THE TWO
        # MEASUREMENTS IS DELIBERATE
        #   "The objects the bucket held at RUN_START" is not a set that only
        #   grows. A game's frame log is one object, `ws/<game>/<date>.jsonl`,
        #   and capture re-uploads it whole every time it appends — a couple a
        #   minute, all day, game or no game. Each re-upload moves that object's
        #   modtime forward, out of everything-older-than-RUN_START. So the set
        #   *shrinks* as the run proceeds, and two measurements of it taken
        #   minutes apart do not agree.
        #
        #   The check takes ~12 minutes (it hashes every local object); the
        #   count below takes seconds and is taken after it. So a frame log
        #   re-uploaded mid-check is in the check's scope and out of the count's,
        #   and matched comes out a little larger than expected — by 1 on a quiet
        #   night and by 18 on a busy one. That was five nights of /fail on pulls
        #   that had transferred and verified everything (#158).
        #
        #   Keeping the count *after* the check pins the direction of that drift:
        #   modtimes only ever move forward, so the later count can only be the
        #   smaller one and matched < expected stays impossible-unless-broken.
        #   Taking it first would flip the sign and fail for the same reason.
        #   What still catches a cutoff that excluded the Archive is the
        #   `expected -gt 0` guard below, NOT the `-ge` one. Both numbers are
        #   measured from the same $RUN_START, so a bad cutoff drives expected
        #   to ~0 as well, and `0 -ge 0` passes happily. Do not delete that
        #   guard on the theory that `-ge` covers it: it does not, and this
        #   whole block is the dead-man's switch.
        expected="$(object_count "$SRC" "${ARCHIVE_FILTERS[@]}" --min-age "$RUN_START")"
        matched="$(grep -oE '[0-9]+ matching files' "$OUT" | head -1 | cut -d' ' -f1 || true)"
        [ -n "${expected:-}" ] && [ "${expected:-0}" -gt 0 ] \
            || fail "the bucket reports ${expected:-no} objects older than $RUN_START — refusing to call that a verified pull"
        [ "${matched:-0}" -ge "$expected" ] \
            || fail "the check covered ${matched:-0} objects but the bucket still held $expected older than $RUN_START — the verification did not cover the Archive"

        # Said out loud rather than tolerated silently: the gap is the count of
        # frame logs capture rewrote while the check was reading, and a night it
        # is unexpectedly large is a night to ask what was being written.
        [ "$matched" -eq "$expected" ] \
            || log "$((matched - expected)) object(s) were re-uploaded during the check and are no longer older than $RUN_START; they were verified as they stood at the start"

        log "verified: all $matched objects the bucket held at $RUN_START are here and match by checksum"
        break
    fi

    [ "$attempt" -lt "$attempts" ] \
        || fail "verification failed after $attempts attempts — the second copy does not hold every object the bucket held at $RUN_START"

    # Not a moving target this time — the scope is pinned to RUN_START, so a
    # difference here is an object that was in the bucket before this run
    # started and did not arrive intact. A failed transfer is the likely cause
    # and re-copying is the cure; three of those failing says something real is
    # wrong and the switch should hear about it.
    log "verification found real differences, so pulling again (attempt $((attempt + 1)))"
done

log "the second copy holds $(object_count "$DEST" "${ARCHIVE_FILTERS[@]}") objects"

heartbeat
log "done"
