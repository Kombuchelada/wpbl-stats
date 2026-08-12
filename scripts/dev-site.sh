#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# dev-site: stand the site up locally and serve it on the tailnet, in one command
#
# WHY THIS EXISTS
#   Looking at the site from another device — a phone, a laptop — is a thing
#   worth doing often, and it was a hand-typed sequence every time, with a cold
#   ingest of 20,000 snapshots in the middle of it (issue #90).
#
# USAGE
#   ./scripts/dev-site.sh up      # build, seed, start, serve; prints the URL
#   ./scripts/dev-site.sh down    # stop serving, stop the stack, keep the data
#   ./scripts/dev-site.sh save    # dump the database as the seed for next time
#   ./scripts/dev-site.sh status  # what is up and what is being served
#   ./scripts/dev-site.sh logs    # the web container's log (add -f to follow)
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_NAME=dev-site

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

log()  { printf '%s [%s] %s\n' "$(date '+%Y-%m-%d %H:%M:%S')" "$SCRIPT_NAME" "$*"; }
fail() { printf '%s [%s] ERROR: %s\n' "$(date '+%Y-%m-%d %H:%M:%S')" "$SCRIPT_NAME" "$*" >&2; exit 1; }

# 8443 rather than 443 because a machine's root serve is usually already
# something else's — on Homelab it proxies a homepage on :3000 — and this script
# has no business deciding what a machine serves at its root.
SERVE_PORT="${SERVE_PORT:-8443}"
# The port docker-compose.yml publishes on loopback. Change one, change the other.
LOCAL_PORT="${LOCAL_PORT:-8090}"

# Always this repo's stack file, wherever the caller invoked from: the droplet's
# stack lives in deploy/ and is nothing to do with this script.
compose() { docker compose -f "$REPO_ROOT/docker-compose.yml" "$@"; }

# The seed lives beside the archive as another thing this machine happens to hold
# a copy of: derived, disposable, and not in git.
SEED="${SEED:-$REPO_ROOT/dev-seed.dump}"
# Where the seed sits while it is on the container's side of the boundary. It is
# removed on every path out; nothing reads it between commands.
IN_CONTAINER_SEED=/tmp/dev-seed.dump
POSTGRES_SERVICE=postgres
# Literals, deliberately not `${POSTGRES_DB:-wpbl}`: docker-compose.yml hardcodes
# both and does not read the environment, so honouring an exported POSTGRES_USER
# here would aim psql at a role the container does not have — and would do it on
# the machines of exactly the people who work with Postgres. Change one, change
# the other.
DB=wpbl
DB_USER=wpbl

# Whether a compose service is up. Read into a variable and matched there, never
# piped into `grep -q`: that exits on its first match, kills `compose ps` with
# SIGPIPE, and under `pipefail` reports "not running" about a service that is.
service_is_running() {
    local running
    running="$(compose ps --status running --services 2>/dev/null || true)"
    # Matched by the shell rather than by a second process, so there is no pipe to
    # break. The newlines around both sides make it a whole-line match: `web` must
    # not be answered by a service called `webhook`.
    case $'\n'"$running"$'\n' in
        *$'\n'"$1"$'\n'*) return 0 ;;
        *) return 1 ;;
    esac
}

psql_scalar() {
    compose exec -T "$POSTGRES_SERVICE" psql -U "$DB_USER" -d "$DB" -tAc "$1" 2>/dev/null | tr -d '[:space:]'
}

# A database nobody has put anything in yet. Asked of the schema rather than of any
# one table, because what makes a restore unsafe is not "no games" — it is any
# structure at all, which means EF has migrated and the web process has been here.
# A psql that cannot answer at all returns the empty string, which is not "0", so
# an unreachable database reads as non-empty and the restore is skipped. That is the
# right way round to be wrong: the failure mode of this guard must never be
# "overwrote something".
database_is_empty() {
    [ "$(psql_scalar "select count(*) from information_schema.tables where table_schema = 'public'")" = "0" ]
}

restore_seed() {
    [ -f "$SEED" ] || { log "no seed at $SEED — the first ingest will be a cold one"; return 0; }

    if ! database_is_empty; then
        log "the database already holds a schema; leaving it alone and letting ingest top it up"
        return 0
    fi

    log "restoring the seed from $SEED"
    compose cp "$SEED" "$POSTGRES_SERVICE:$IN_CONTAINER_SEED" >/dev/null \
        || fail "could not copy the seed into the postgres container"
    # --no-owner because the dump's owner is whatever role wrote it; no --clean and
    # no --create because this only ever runs against a database proved empty one
    # line above, and a restore that can drop is a restore that can drop the wrong
    # thing.
    #
    # --single-transaction is what makes a failure retryable. The guard above asks
    # whether the database is empty, so a restore that dies halfway would answer
    # that question "no" for ever after — every later `up` would decline to seed a
    # database it had itself half-filled. All or nothing keeps the guard honest.
    compose exec -T "$POSTGRES_SERVICE" \
        pg_restore -U "$DB_USER" -d "$DB" --no-owner --single-transaction "$IN_CONTAINER_SEED" \
        || { compose exec -T "$POSTGRES_SERVICE" rm -f "$IN_CONTAINER_SEED" || true
             fail "pg_restore failed and rolled back — the database is still empty; re-save or delete $SEED"; }
    compose exec -T "$POSTGRES_SERVICE" rm -f "$IN_CONTAINER_SEED"
    log "seeded: $(psql_scalar 'select count(*) from "Games"') games, $(psql_scalar 'select count(*) from "IngestedSnapshots"') snapshots already ingested"
}

cmd_up() {
    command -v docker >/dev/null || fail "docker not found"

    # Created here rather than left to the bind mount in docker-compose.yml: Docker
    # makes a missing mount source itself, as root, and the next archive-pull.sh
    # then fails on permissions and needs sudo to clear up.
    if [ ! -d "$REPO_ROOT/archive" ]; then
        log "no ./archive on this machine — the site will come up with an empty schedule"
        mkdir -p "$REPO_ROOT/archive" || fail "could not create $REPO_ROOT/archive"
    fi

    # Postgres alone first, and only then the seed: the restore has to happen before
    # the web process migrates the database out from under it.
    log "starting postgres"
    compose up -d --wait "$POSTGRES_SERVICE" || fail "postgres did not come up"
    restore_seed

    log "building and starting the site"
    compose up -d --build web || fail "the web container did not come up"

    log "waiting for the site to answer on :$LOCAL_PORT"
    for _ in $(seq 120); do
        curl -fsS -o /dev/null "http://127.0.0.1:$LOCAL_PORT/health" 2>/dev/null && break
        sleep 1
    done
    curl -fsS -o /dev/null "http://127.0.0.1:$LOCAL_PORT/health" 2>/dev/null \
        || fail "the site never answered /health — try: ./scripts/dev-site.sh logs"

    cmd_serve
    log "ingest is still running in the background; ./scripts/dev-site.sh status counts it"
}

cmd_serve() {
    command -v tailscale >/dev/null || { log "tailscale not found — the site is at http://127.0.0.1:$LOCAL_PORT"; return 0; }

    tailscale serve --bg --https="$SERVE_PORT" "http://127.0.0.1:$LOCAL_PORT" >/dev/null \
        || fail "tailscale serve failed — is this machine on the tailnet?"

    # --peers=false so the only DNSName in the document is this machine's. Without
    # it the first match is whichever node the daemon happened to serialise first,
    # and the script would confidently print a URL for someone else's laptop.
    #
    # `|| true` because this is only how the URL gets printed, and the serve above
    # has already succeeded by the time we get here. Without it, `pipefail` hands
    # grep's "no match" to `set -e` and the script dies right at the end of a
    # successful `up` — no URL, no error, and the fallback below unreachable.
    host="$(tailscale status --peers=false --json 2>/dev/null | grep -o '"DNSName": *"[^"]*"' | head -1 | cut -d'"' -f4 || true)"
    host="${host%.}"
    log "serving at https://${host:-<this machine>}:$SERVE_PORT"
}

cmd_status() {
    compose ps
    if service_is_running "$POSTGRES_SERVICE"; then
        log "ingested: $(psql_scalar 'select count(*) from "IngestedSnapshots"') snapshots, $(psql_scalar 'select count(*) from "Games"') games"
    fi
    tailscale serve status 2>/dev/null || true
}

cmd_save() {
    service_is_running "$POSTGRES_SERVICE" \
        || fail "postgres is not running — there is nothing to save (./scripts/dev-site.sh up)"

    # Every exit from here removes the container-side copy, including the failures
    # below — enumerating the paths by hand is what left it behind before.
    trap 'compose exec -T "$POSTGRES_SERVICE" rm -f "$IN_CONTAINER_SEED" >/dev/null 2>&1 || true' RETURN

    log "dumping $DB"
    # Written inside the container and copied out, rather than streamed to a local
    # file: pg_restore has to read the result back as a seekable file, and the whole
    # point of doing that is to catch a bad dump before it becomes the seed.
    # --format=custom rather than SQL text for the same reason pg-backup.sh uses
    # it: it carries a table of contents that can be read back.
    compose exec -T "$POSTGRES_SERVICE" \
        pg_dump -U "$DB_USER" -d "$DB" --format=custom -f "$IN_CONTAINER_SEED" \
        || fail "pg_dump failed"

    # Read it back before it is believed in. Through the same image that wrote it,
    # so the reader is never older than the writer.
    toc="$(compose exec -T "$POSTGRES_SERVICE" pg_restore --list "$IN_CONTAINER_SEED" 2>&1)" \
        || fail "the dump is not readable by pg_restore: $(printf '%s\n' "$toc" | tail -3)"
    tables="$(printf '%s\n' "$toc" | grep -c 'TABLE DATA' || true)"
    [ "$tables" -gt 0 ] || fail "the dump parses but holds no table data — that is not a seed"

    compose cp "$POSTGRES_SERVICE:$IN_CONTAINER_SEED" "$SEED.part" >/dev/null \
        || fail "could not copy the dump out of the postgres container"

    # Into place only now: an interrupted save leaves the previous good seed rather
    # than a plausible-looking stub.
    mv "$SEED.part" "$SEED"
    log "seed saved: $SEED ($(du -h "$SEED" | cut -f1), $tables tables)"
}

serve_off() {
    # A machine with no tailscale is not a machine with a serve left running, so
    # that is a success, not the warning below.
    command -v tailscale >/dev/null || return 0
    # One port, turned off by name. Never `tailscale serve reset`: the serve
    # config belongs to the machine, not to this project, and a reset takes down
    # whatever else the box was serving without saying so.
    tailscale serve --https="$SERVE_PORT" off >/dev/null 2>&1
}

cmd_down() {
    # Reported after the fact, and honestly. A serve this fails to remove keeps
    # proxying :$SERVE_PORT at a container that is about to stop, so tailnet
    # devices get a connection error — saying "no longer serving" before trying
    # is how that goes unnoticed.
    if serve_off; then
        log "no longer serving on :$SERVE_PORT"
    else
        log "could not turn off the serve on :$SERVE_PORT — check: tailscale serve status"
    fi
    # No `-v`. The pgdata volume is what makes the next `up` quick, and a stack
    # that is merely stopped costs nothing to leave lying there.
    compose down
    log "stack stopped; the database volume is still there"
}

case "${1:-}" in
    up) cmd_up ;;
    down) cmd_down ;;
    save) cmd_save ;;
    status) cmd_status ;;
    # Pinned to this stack file like every other call, so the hint a failing `up`
    # prints is one that is safe to type wherever the checkout happens to be.
    logs) shift; compose logs "${@:-web}" ;;
    *) fail "usage: dev-site.sh up|down|save|status|logs" ;;
esac
