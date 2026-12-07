#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# access-log-pull: fetch the origin's HTTP access log down to Homelab, nightly
#
# WHY THIS EXISTS
#   The droplet keeps 30 days of access log and then rolls it off (#62,
#   deploy/Caddyfile). Thirty days is the right amount to keep on an
#   internet-facing box holding visitor IP addresses, and the wrong amount to
#   answer "is this season busier than last". This is the long copy, on a
#   machine with a disk and no public address.
#
#   It is also the only copy that survives the droplet. Cloudflare's Free plan
#   retains 8 days of detail; rebuild the box without this and the site's entire
#   traffic history goes with it.
#
# PULL, NOT PUSH — but NOT for the same reason as archive-pull.sh
#   Homelab fetches; nothing on the droplet sends. Be precise about what that
#   buys here, because it is less than it buys next door: archive-pull can say
#   "no credential that reaches Homelab exists on the droplet", and this cannot,
#   since Homelab plainly holds SSH access to the box. What the direction does
#   guarantee is the half that matters for a log: the droplet cannot write to
#   Homelab, so a compromise there cannot reach back and rewrite the record of
#   what it did. A log the logged machine can edit is not evidence.
#
#   It connects as `deploy`, not root, and reads the files because the log
#   directory is group-owned by `wpbl` (deploy/README.md). Root SSH in a cron
#   job to copy a log file is more authority than the job needs.
#
# NO --delete, EVER — the same warning as archive-pull.sh, for the same reason
#   The droplet expires rolled logs at 30 days. That expiry is a property of the
#   droplet's disk, not a decision about the record, and --delete would faithfully
#   replicate it into the only copy that was supposed to outlive it. Every
#   possible drift is then "Homelab has more than the droplet", which is the
#   entire point of the job.
#
#   rsync still *mirrors* the live access.log in place, and that is wanted: when
#   Caddy rolls, yesterday's lines move into a .gz we also fetch and access.log
#   starts empty. Because the copy is a mirror rather than an append, no line
#   ever appears twice in the destination — which is what makes the DuckDB
#   recipes in deploy/ANALYTICS.md safe to point at the whole directory.
#
# NO DEAD-MAN'S SWITCH, DELIBERATELY
#   Every other unattended job in deploy/MONITORING.md has one, and this does
#   not. The switches exist for work that cannot be redone: a missed pg_dump is a
#   night with no backup, a missed Archive pull is a night the only second copy
#   did not happen. A missed log pull is none of that — the droplet is still
#   holding those lines, for 30 days, and tomorrow's run collects them. The cost
#   of a fourth alert that fires for something self-healing is that people learn
#   to ignore the other three.
#
#   That reasoning expires if the droplet's retention ever drops below the gap
#   this job can silently leave. Shorten `roll_keep_for` and this needs a switch.
#
# USAGE
#   ./scripts/access-log-pull.sh
#   DRY_RUN=1 ./scripts/access-log-pull.sh    # report what would transfer
#
# IT LANDS IN THE VAULT'S CONTRACT DIRECTORY, NOT IN backups/
#   The destination moved to $WPBL_DATA_ROOT/wpbl-only/wpbl-access when the Vault was
#   built (#114, ADR-0009). That directory is the contract: being under it is
#   what gets a thing copied off this machine, encrypted, every night. This log
#   is the reason the contract exists — it holds visitor addresses, so the
#   Spaces bucket is deliberately closed to it (deploy/ANALYTICS.md), and until
#   the Vault it had exactly one durable copy. Move this destination back out
#   from under wpbl-only and the long copy stops leaving Homelab, silently.
#
#   THIS JOB'S OWN LOG DOES NOT GO IN THERE. It used to sit beside the logs it
#   fetches, and under wpbl-only that is a trap: the Vault push at 06:30 reads
#   the directory this job is still appending to, so on a night the pull ran
#   long the push's verification would find a file that had grown since it
#   started and redden a switch on a copy that was fine. The cron line below
#   writes it one level up, outside the Vault's source.
#
# CRON (05:30 daily — after archive-pull's 04:30 and the sibling repo's 05:00,
# and before the Vault push's 06:30, which copies what this leaves):
#   30 5 * * * ~/wpbl-stats/scripts/access-log-pull.sh >> $WPBL_DATA_ROOT/backups/wpbl-access-pull.log 2>&1
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_NAME=access-log-pull
# shellcheck source=archive-lib.sh
source "$(dirname "${BASH_SOURCE[0]}")/archive-lib.sh"

LOCKFILE="${ACCESS_LOG_PULL_LOCKFILE:-/tmp/wpbl-access-log-pull.lock}"

load_env DRY_RUN ACCESS_LOG_PULL_DEST ACCESS_LOG_PULL_SRC
DRY_RUN="${DRY_RUN:-0}"

# The droplet answers to wpbl-stats-1, not wpbl-stats: an earlier, since-deleted
# node holds the unsuffixed name and Tailscale does not hand a name back.
SRC="${ACCESS_LOG_PULL_SRC:-deploy@wpbl-stats-1:/var/log/wpbl/caddy/}"
DEST="${ACCESS_LOG_PULL_DEST:-${WPBL_DATA_ROOT:?set WPBL_DATA_ROOT in .env}/wpbl-only/wpbl-access}"

# --- Single instance --------------------------------------------------------
if [ "${ACCESS_LOG_PULL_LOCKED:-0}" != "1" ]; then
    export ACCESS_LOG_PULL_LOCKED=1
    status=0
    /usr/bin/flock -n -E 75 "$LOCKFILE" "$0" "$@" || status=$?
    if [ "$status" -eq 75 ]; then
        fail "a previous pull is still running (holds $LOCKFILE)"
    fi
    exit "$status"
fi

command -v rsync >/dev/null || fail "rsync not found — sudo apt-get install rsync"

# The one thing worse than not pulling is pulling into the wrong place. If the
# destination is not there yet but the pre-Vault one still is, the move in
# scripts/wizard-vault.sh has not happened — and mkdir would cheerfully create
# an empty new directory and refill it from the droplet's 30 days, leaving the
# years of history orphaned at the old path where nothing copies it off the
# machine. Two directories both looking plausible is the failure; say so instead.
# Only when nobody asked for somewhere else. A caller that passed
# ACCESS_LOG_PULL_DEST has said where it wants the bytes, and refusing that
# because an unrelated directory exists would break every by-hand run and every
# test the moment the migration is done.
LEGACY_DEST="${WPBL_DATA_ROOT:-/nonexistent}/backups/wpbl-access"
if [ -z "${ACCESS_LOG_PULL_DEST:-}" ] && [ ! -d "$DEST" ] && [ -d "$LEGACY_DEST" ] && [ ! -L "$LEGACY_DEST" ]; then
    fail "$DEST does not exist but $LEGACY_DEST does — the long copy has not been moved into the Vault's directory yet; run scripts/wizard-vault.sh (#114, ADR-0009)"
fi

# Only the leaf is ours to create. `mkdir -p` on the whole path would, with
# $WPBL_DATA_ROOT unmounted, build the tree on the root disk and quietly write the
# long copy to the one disk it is not supposed to be on.
#
# Deliberately *after* the migration check above. This one cannot tell "the disk
# is not mounted" from "the Vault directory does not exist yet", and once DEST
# defaults under $VAULT_ROOT the second is the ordinary state of every machine
# that has not run the wizard — so checking it first answered a fresh install
# with "is the disk mounted?", which is the wrong thing to go and look at.
[ -d "$(dirname "$DEST")" ] || fail "$(dirname "$DEST") does not exist — is the disk holding it mounted?"

mkdir -p "$DEST" || fail "cannot create $DEST"

# No --delete. See the header; this is the line people 'fix'.
ARGS=(--archive --compress --human-readable --stats)
LABEL=""
if [ "$DRY_RUN" = "1" ]; then
    ARGS+=(--dry-run)
    LABEL=" (dry run)"
fi

log "pulling $SRC -> $DEST$LABEL"
rsync "${ARGS[@]}" "$SRC" "$DEST/" \
    || fail "rsync failed — can this user reach the droplet, and is /var/log/wpbl/caddy group-readable by wpbl? (deploy/README.md)"

# --- Did it actually arrive? ------------------------------------------------
# rsync exits 0 having transferred nothing at all, which is indistinguishable
# from success unless something looks. The live log is the one file that always
# exists on a serving origin, so its absence means the mount, the path or the
# permissions are wrong rather than that today was quiet.
if [ "$DRY_RUN" != "1" ]; then
    [ -s "$DEST/access.log" ] \
        || fail "$DEST/access.log is missing or empty after a successful rsync — the source path is probably wrong, or Caddy is not logging"
    log "holding $(find "$DEST" -name 'access*.log*' | wc -l) log files, $(du -sh "$DEST" | cut -f1) on disk"
fi

log "done$LABEL"
