#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# pg-backup: nightly pg_dump from the droplet into the bucket, verified
#
# WHY THIS EXISTS
#   The database is derived data — every row in it can be rebuilt by replaying
#   the Archive through ingest — so this is not the thing that saves the season;
#   the Archive is (ADR-0003). What it saves is *time*. A replay of the whole
#   Archive is an hours-long job with the site serving nothing halfway through;
#   restoring one of these is minutes. That is the entire argument for it, and
#   it is why fourteen days of dumps is plenty: a dump older than that would be
#   slower to reconcile than a replay.
#
# WHERE IT RUNS
#   On the droplet, from the repo checkout at /opt/wpbl-stats, as root, from
#   cron. Root because the credentials live in a root-owned env file: the key
#   this uses is READ-WRITE on the bucket, which is exactly the key the web
#   process is deliberately not given, so it must not be readable by the deploy
#   user or by anything in the web container.
#
# THE DUMP IS READ BACK BEFORE IT IS UPLOADED
#   `pg_dump | gzip | upload` is the obvious shape and it is the one that
#   silently stores truncated dumps: a dump that dies halfway still produces a
#   perfectly uploadable object, and nobody finds out until the restore. So the
#   dump lands on disk, `pg_restore --list` reads it back, and only a dump that
#   parses gets sent. Custom format (-Fc) rather than SQL text for the same
#   reason: it carries a table of contents that can be checked, and it restores
#   selectively.
#
# THE DEAD-MAN'S SWITCH
#   A backup that silently stops running is worse than no backup, because it is
#   believed in. Only a verified upload pings success; a failure pings /fail,
#   and a night this never runs pings nothing at all, which is what the switch
#   exists to notice. Set PG_BACKUP_HEALTHCHECK_URL in the env file.
#
# RETENTION IS THE BUCKET'S JOB, NOT THIS SCRIPT'S
#   A 14-day expiration rule on the `backups/` prefix does the deleting
#   (terraform/spaces.tf). Nothing here deletes anything, on either side: a
#   backup script that can delete is one bug away from being the thing that
#   destroys what it was protecting.
#
# CRON (03:00 daily, in root's crontab on the droplet — an hour with no WPBL
# game in progress, and well clear of Homelab's 04:30 Archive pull):
#   0 3 * * * /opt/wpbl-stats/scripts/pg-backup.sh >> /var/log/wpbl-pg-backup.log 2>&1
#
# USAGE
#   ./scripts/pg-backup.sh
#   DRY_RUN=1 ./scripts/pg-backup.sh    # dump and verify, upload nothing
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_NAME=pg-backup

# The droplet's checkout holds nothing secret — the secrets are root-owned under
# /etc/wpbl — so this script reads a different env file than Homelab's scripts
# do. Its own file, not wpbl.env: that one is readable by the deploy user
# through the wpbl group, and this one carries the read-write Spaces key.
WPBL_ENV_FILE="${WPBL_ENV_FILE:-/etc/wpbl/backup.env}"
# shellcheck source=archive-lib.sh
source "$(dirname "${BASH_SOURCE[0]}")/archive-lib.sh"

LOCKFILE="${PG_BACKUP_LOCKFILE:-/tmp/wpbl-pg-backup.lock}"

# Before the lock, so that failing to get it can still be reported.
load_env DRY_RUN PG_BACKUP_DIR PG_BACKUP_HEALTHCHECK_URL POSTGRES_CONTAINER
DRY_RUN="${DRY_RUN:-0}"

HEARTBEAT_URL="${PG_BACKUP_HEALTHCHECK_URL:-}"
HEARTBEAT_URL_NAME=PG_BACKUP_HEALTHCHECK_URL

# --- Single instance --------------------------------------------------------
# Two dumps at once would double the load on a box that is also capturing a
# game. -n rather than -w: tomorrow night is soon enough.
if [ "${PG_BACKUP_LOCKED:-0}" != "1" ]; then
    export PG_BACKUP_LOCKED=1
    status=0
    /usr/bin/flock -n -E 75 "$LOCKFILE" "$0" "$@" || status=$?
    if [ "$status" -eq 75 ]; then
        heartbeat /fail
        fail "a previous backup is still running (holds $LOCKFILE)"
    fi
    exit "$status"
fi

CONTAINER="${POSTGRES_CONTAINER:-wpbl-postgres-1}"
DB="${POSTGRES_DB:-wpbl}"
DB_USER="${POSTGRES_USER:-wpbl}"
# /var/tmp, not /tmp: disk-backed where /tmp is a tmpfs, and a dump does not
# belong in RAM on a box that is also holding a websocket open.
WORKDIR="${PG_BACKUP_DIR:-/var/tmp/wpbl-pg-backup}"

command -v rclone >/dev/null || fail "rclone not found — apt-get install rclone"
command -v docker >/dev/null || fail "docker not found"
docker inspect "$CONTAINER" >/dev/null 2>&1 || fail "no container named $CONTAINER — is the stack up?"

use_spaces_key CAPTURE

STAMP="$(date -u '+%Y%m%dT%H%M%SZ')"
NAME="wpbl-$STAMP.dump"

mkdir -p "$WORKDIR" || fail "cannot create $WORKDIR"
# Every exit from here reports: a run that dies on a full disk is exactly the
# run the switch must hear about, and it would otherwise look like the silence
# of a machine that was simply switched off.
trap 'rc=$?; rm -f "$WORKDIR/$NAME"; [ "$rc" -eq 0 ] || heartbeat /fail; exit "$rc"' EXIT
heartbeat /start

# --- Dump -------------------------------------------------------------------
# Through the container's unix socket, which the postgres image trusts locally,
# so no password crosses anything and none is stored here. --format=custom is
# already compressed; piping it through gzip would only make it opaque to
# pg_restore --list.
log "dumping $DB from $CONTAINER"
if ! docker exec "$CONTAINER" pg_dump -U "$DB_USER" -d "$DB" --format=custom > "$WORKDIR/$NAME"; then
    fail "pg_dump failed"
fi

size="$(stat -c %s "$WORKDIR/$NAME")"
[ "$size" -gt 0 ] || fail "pg_dump produced an empty file"

# --- Read it back -----------------------------------------------------------
# The check that makes this a backup rather than a file. pg_restore runs from
# the same image the database runs, so the reader is never older than the
# writer — a newer dump format read by an older pg_restore is a failure that
# only appears during a restore.
image="$(docker inspect -f '{{.Config.Image}}' "$CONTAINER")"
toc="$(docker run --rm -v "$WORKDIR:/backup:ro" "$image" pg_restore --list "/backup/$NAME" 2>&1)" \
    || fail "the dump is not readable by pg_restore: $(echo "$toc" | tail -3)"
tables="$(printf '%s\n' "$toc" | grep -c 'TABLE DATA' || true)"
[ "$tables" -gt 0 ] || fail "the dump parses but contains no table data — that is not a backup of anything"
log "dumped $(numfmt --to=iec "$size" 2>/dev/null || echo "$size bytes") covering $tables tables"

# --- Upload -----------------------------------------------------------------
DEST="spaces:$ARCHIVE_BUCKET/backups/$NAME"
if [ "$DRY_RUN" = "1" ]; then
    log "dry run: verified dump not uploaded to $DEST"
    exit 0
fi

log "uploading $DEST"
# copyto, not copy: the object is named, not derived from a directory walk.
# rclone verifies the hash after the transfer and fails if it disagrees.
rclone copyto "$WORKDIR/$NAME" "$DEST" "${ARCHIVE_RCLONE_ARGS[@]}" \
    || fail "upload failed"

# Ask the bucket what it holds rather than trusting the exit code: this is the
# last moment anyone looks at this object until the day it is needed.
# No pipe into `head`: under `pipefail` a reader that exits first kills rclone
# with SIGPIPE and the whole check reports failure, which here would mean
# pinging /fail about a backup that landed perfectly. One object, one line.
remote_size="$(rclone lsf "$DEST" --format s)"
remote_size="${remote_size%%$'\n'*}"
[ "$remote_size" = "$size" ] \
    || fail "the bucket holds $remote_size bytes but the dump is $size — refusing to call that a backup"

log "backup complete: backups/$NAME ($size bytes), expiring in 14 days"
heartbeat
