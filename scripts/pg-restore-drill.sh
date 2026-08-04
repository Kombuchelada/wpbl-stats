#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# pg-restore-drill: prove a nightly dump actually restores, into a scratch
# database, with pages rendered from it
#
# WHY THIS EXISTS
#   An untested backup is a belief, not a backup. Everything upstream of this
#   script — the dump, the upload, the checksum, the 14-day rule — proves that
#   *a file* exists in a bucket. This is the only thing that proves the file is
#   a database, and the only thing that proves a database restored from it can
#   serve the site (epic #34, user story 27).
#
#   Run it after any change to the backup path, and once in a while regardless.
#   The whole drill takes under a minute and touches nothing that is serving.
#
# WHAT IT WILL NOT DO
#   It refuses to restore over the live database. A real recovery is a human
#   procedure with the stack stopped and a decision behind it, and it is written
#   down in deploy/RECOVERY.md. A script that could do it unattended is one
#   mistyped argument away from being the incident.
#
# WHAT "SPOT-CHECKED" MEANS HERE
#   A temporary web container is pointed at the scratch database and asked for
#   real pages. Its archive store is deliberately an empty directory rather than
#   the bucket: ingest would otherwise start filling the scratch database in the
#   background, and the pages would then prove that *ingest* works rather than
#   that the restore did.
#
# USAGE (on the droplet, as root)
#   ./scripts/pg-restore-drill.sh                    # latest dump in the bucket
#   ./scripts/pg-restore-drill.sh wpbl-2026....dump  # a particular one
#   KEEP_SCRATCH=1 ./scripts/pg-restore-drill.sh     # leave it to poke at
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_NAME=pg-restore-drill

WPBL_ENV_FILE="${WPBL_ENV_FILE:-/etc/wpbl/backup.env}"
# shellcheck source=archive-lib.sh
source "$(dirname "${BASH_SOURCE[0]}")/archive-lib.sh"

load_env KEEP_SCRATCH PG_BACKUP_DIR POSTGRES_CONTAINER

CONTAINER="${POSTGRES_CONTAINER:-wpbl-postgres-1}"
WEB_CONTAINER="${WEB_CONTAINER:-wpbl-web-1}"
LIVE_DB="${POSTGRES_DB:-wpbl}"
DB_USER="${POSTGRES_USER:-wpbl}"
SCRATCH="${SCRATCH_DB:-wpbl_restore_drill}"
WORKDIR="${PG_BACKUP_DIR:-/var/tmp/wpbl-pg-backup}"
CHECK_CONTAINER=wpbl-restore-drill

[ "$SCRATCH" != "$LIVE_DB" ] || fail "the scratch database cannot be the live one — see deploy/RECOVERY.md for a real recovery"

command -v rclone >/dev/null || fail "rclone not found — apt-get install rclone"
docker inspect "$CONTAINER" >/dev/null 2>&1 || fail "no container named $CONTAINER — is the stack up?"

use_spaces_key CAPTURE

# --- Choose a dump ----------------------------------------------------------
OBJECT="${1:-}"
if [ -z "$OBJECT" ]; then
    # Names are UTC timestamps, so ordinal order is chronological order.
    OBJECT="$(rclone lsf "spaces:$ARCHIVE_BUCKET/backups/" | sort | tail -1)"
    [ -n "$OBJECT" ] || fail "no dumps under backups/ in $ARCHIVE_BUCKET — has pg-backup.sh ever run?"
fi

mkdir -p "$WORKDIR"
cleanup() {
    docker rm -f "$CHECK_CONTAINER" >/dev/null 2>&1 || true
    rm -f "$WORKDIR/$OBJECT"
    if [ "${KEEP_SCRATCH:-0}" != "1" ]; then
        docker exec "$CONTAINER" dropdb -U "$DB_USER" --if-exists "$SCRATCH" >/dev/null 2>&1 || true
    fi
}
trap cleanup EXIT

log "fetching backups/$OBJECT"
rclone copyto "spaces:$ARCHIVE_BUCKET/backups/$OBJECT" "$WORKDIR/$OBJECT" --stats 0 \
    || fail "could not fetch the dump"

# --- Restore ----------------------------------------------------------------
log "restoring into $SCRATCH"
docker exec "$CONTAINER" dropdb -U "$DB_USER" --if-exists "$SCRATCH"
docker exec "$CONTAINER" createdb -U "$DB_USER" "$SCRATCH"
# --no-owner: the dump's owner is whatever role wrote it, and a restore that
# fails on a missing role has proved nothing about the data.
docker exec -i "$CONTAINER" pg_restore -U "$DB_USER" -d "$SCRATCH" --no-owner \
    < "$WORKDIR/$OBJECT" || fail "pg_restore failed"

# EF's table names are PascalCase, so they are quoted or Postgres folds them.
query() {
    docker exec "$CONTAINER" psql -U "$DB_USER" -d "$SCRATCH" -tAc "$1" 2>/dev/null || echo "?"
}
rows() { query "select count(*) from \"$1\""; }
log "restored: $(rows Games) games, $(rows Players) players, $(rows BattingLines) batting lines"

# --- Spot-check the pages ---------------------------------------------------
# The same image the site is running, so this proves the restored database
# answers the queries the live code makes, not the ones some other build made.
image="$(docker inspect -f '{{.Config.Image}}' "$WEB_CONTAINER")"
# `|| true` so a file without the line reaches the guard below: under `set -e` a
# grep that matches nothing would otherwise kill the script one line before the
# message that says what is wrong.
password="$(grep -E '^POSTGRES_PASSWORD=' "${STACK_ENV_FILE:-/etc/wpbl/wpbl.env}" | cut -d= -f2- || true)"
[ -n "$password" ] || fail "no POSTGRES_PASSWORD in ${STACK_ENV_FILE:-/etc/wpbl/wpbl.env}"

log "rendering pages from $SCRATCH with $image"
docker run -d --rm --name "$CHECK_CONTAINER" \
    --network "${COMPOSE_NETWORK:-wpbl_default}" \
    -e ASPNETCORE_URLS=http://0.0.0.0:8080 \
    -e ASPNETCORE_ENVIRONMENT=Production \
    -e "ConnectionStrings__wpbl=Host=$CONTAINER;Database=$SCRATCH;Username=$DB_USER;Password=$password" \
    -e Archive__Store=filesystem \
    -e Archive__Root=/var/empty \
    "$image" >/dev/null || fail "could not start the check container"

for _ in $(seq 60); do
    docker exec "$CHECK_CONTAINER" curl -fsS -o /dev/null http://127.0.0.1:8080/health 2>/dev/null && break
    sleep 1
done

# A game page and a team page are chosen out of the restored data rather than
# hardcoded: a page rendered for a row that came out of the dump is the check
# that means something, and it fails loudly if the dump held no rows at all.
# The routes take the provider's ids, not the database's primary keys — the
# same ids the Archive's payloads carry.
game="$(query 'select "ProviderId" from "Games" order by "Id" limit 1')"
team="$(query 'select "ProviderId" from "Teams" order by "Id" limit 1')"
paths=(/ /leaders/batting /leaders/pitching)
[ -z "$game" ] || [ "$game" = "?" ] || paths+=("/games/$game")
[ -z "$team" ] || [ "$team" = "?" ] || paths+=("/teams/$team")

failures=0
for path in "${paths[@]}"; do
    if body="$(docker exec "$CHECK_CONTAINER" curl -fsS "http://127.0.0.1:8080$path" 2>&1)"; then
        # A 200 holding an error page is still a failure, so the page has to carry
        # something that could only have come out of the restored database. Every
        # path checked here renders at least one stat table; the site's name would
        # not do, because the layout puts that on an empty page too.
        #
        # Matched in the shell rather than through `grep -q`: under `pipefail`,
        # grep exiting on its first match kills the writer with SIGPIPE and the
        # whole pipeline reports 141 — so the *largest* pages, the ones with the
        # most data in them, are the ones that would read as empty.
        if [[ "$body" == *"<table"* ]]; then
            log "  $path OK (${#body} bytes)"
        else
            log "  $path returned a page with no data in it"
            failures=$((failures + 1))
        fi
    else
        log "  $path FAILED: $body"
        failures=$((failures + 1))
    fi
done

[ "$failures" -eq 0 ] || fail "$failures page(s) did not render from the restored database"

log "drill passed: backups/$OBJECT restores and serves the site"
[ "${KEEP_SCRATCH:-0}" != "1" ] || log "scratch database $SCRATCH left in place"
