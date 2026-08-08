#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# reconciliation-check: nightly sweep for games whose watch window closed while
# they were still quarantined
#
# WHY THIS EXISTS
#   A quarantined game is not, by itself, an emergency: the provider revises
#   play-by-play for days after a game is final, and a game that does not
#   reconcile tonight often reconciles by itself later — the 2026-08-07 game
#   healed its own missing-id defect within hours. So quarantine is reported on
#   the site (the footer notice and /quarantine) and logged by the ingestor, and
#   nothing here pages anyone about it.
#
#   What this watches for is the *terminal* case: capture stops listening to a
#   game `Capture__ReconciliationDays` after it completes, and once it has
#   stopped, no correction the provider ever publishes will be captured. A game
#   still quarantined at that point is not waiting for anything. Its derived
#   lines are permanently absent from every season total on the site, and the
#   only remaining fix is a parser change made against snapshots already in the
#   Archive. That is the thing worth hearing about, and it is invisible
#   otherwise: nothing errors, nothing stops, the site just quietly holds a game
#   back forever.
#
# WHY IT IS NOT THE SAME SHAPE AS THE OTHER THREE SWITCHES
#   The nightly dump and the Archive pull are watched because they might stop
#   running. This job is watched for that too — a sweep that stops sweeping is a
#   sweep that will never find anything — but it also has something to *say*,
#   which the others do not. So it pings /fail on a finding as well as on a
#   failure: the switch alerts either when the job stops running or when it
#   finds a game past saving. Both mean a human is needed; neither self-heals.
#
# WHERE IT RUNS
#   On the droplet, from the repo checkout at /opt/wpbl-stats, as root, from
#   cron. Root for the same reason pg-backup.sh is: it reaches the database
#   through `docker exec`, and it reads a root-only env file.
#
# CRON (05:00 daily, in root's crontab on the droplet — clear of the 03:00 dump
# and of any game still going):
#   0 5 * * * /opt/wpbl-stats/scripts/reconciliation-check.sh >> /var/log/wpbl-reconciliation.log 2>&1
#
# USAGE
#   ./scripts/reconciliation-check.sh
#   DRY_RUN=1 ./scripts/reconciliation-check.sh    # report, touch no switch
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_NAME=reconciliation-check

WPBL_ENV_FILE="${WPBL_ENV_FILE:-/etc/wpbl/reconciliation.env}"
# shellcheck source=archive-lib.sh
source "$(dirname "${BASH_SOURCE[0]}")/archive-lib.sh"

load_env DRY_RUN RECONCILIATION_HEALTHCHECK_URL POSTGRES_CONTAINER RECONCILIATION_DAYS
DRY_RUN="${DRY_RUN:-0}"

HEARTBEAT_URL="${RECONCILIATION_HEALTHCHECK_URL:-}"
HEARTBEAT_URL_NAME=RECONCILIATION_HEALTHCHECK_URL

CONTAINER="${POSTGRES_CONTAINER:-wpbl-postgres-1}"
DB="${POSTGRES_DB:-wpbl}"
DB_USER="${POSTGRES_USER:-wpbl}"
# Must match Capture__ReconciliationDays on this box, which is what actually
# decides when listening stops. Kept as its own setting rather than read out of
# capture.env so this script needs no access to capture's credentials; the two
# are checked against each other in deploy/MONITORING.md.
DAYS="${RECONCILIATION_DAYS:-12}"

# Armed before the environment is checked, not after: a stack that is down is
# exactly the run the switch must hear about, and a trap installed below these
# checks would let that exit silently and wait on the grace period instead.
trap 'rc=$?; [ "$rc" -eq 0 ] || heartbeat /fail; exit "$rc"' EXIT

command -v docker >/dev/null || fail "docker not found"
docker inspect "$CONTAINER" >/dev/null 2>&1 || fail "no container named $CONTAINER — is the stack up?"

heartbeat /start

# A game ages from when it completed, falling back to its scheduled start — the
# same "ended" that Schedule.IntentFor measures the watch from, so this closes
# when capture closes. A game with neither timestamp cannot be aged and is
# counted as still open rather than guessed about.
query() {
    docker exec -i "$CONTAINER" psql -U "$DB_USER" -d "$DB" -qtAX -F'|' -v ON_ERROR_STOP=1 -c "$1"
}

sql_past_window="
SELECT g.\"ProviderId\",
       to_char(COALESCE(g.\"CompletedAt\", g.\"ScheduledStart\") AT TIME ZONE 'UTC',
               'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"'),
       cardinality(g.\"QuarantineReasons\")
FROM \"Games\" g
WHERE cardinality(g.\"QuarantineReasons\") > 0
  AND COALESCE(g.\"CompletedAt\", g.\"ScheduledStart\") IS NOT NULL
  AND COALESCE(g.\"CompletedAt\", g.\"ScheduledStart\") < now() - (interval '1 day' * $DAYS)
ORDER BY 2;"

sql_quarantined_total="SELECT count(*) FROM \"Games\" WHERE cardinality(\"QuarantineReasons\") > 0;"

total="$(query "$sql_quarantined_total")" || fail "could not query the database"
past_window="$(query "$sql_past_window")" || fail "could not query the database"

if [ -z "$past_window" ]; then
    if [ "$total" = "0" ]; then
        summary="No quarantined games."
    else
        summary="$total quarantined, all still inside the ${DAYS}-day watch window."
    fi
    log "$summary"
    heartbeat "" "$summary"
    exit 0
fi

# A finding. Named individually: the point of the alert is to say which game,
# and "one game" would send whoever reads it back to the site to find out.
detail=""
while IFS='|' read -r provider_id ended reasons; do
    [ -n "$provider_id" ] || continue
    line="$provider_id (ended $ended, $reasons discrepancies) https://wpblstats.com/games/$provider_id"
    log "PAST WINDOW: $line"
    detail="${detail}${line}"$'\n'
done <<< "$past_window"

count="$(printf '%s' "$past_window" | grep -c . || true)"
summary="$count game(s) still quarantined after the ${DAYS}-day watch window closed — capture has stopped, so no provider correction can reach them:
$detail
Of $total quarantined in total. See https://wpblstats.com/quarantine"

log "reporting $count game(s) past the window"
# /fail rather than a plain ping: this is the alert, not the heartbeat. The
# switch is then down until a later run finds nothing, which is the right
# behaviour — the condition does not clear on its own.
heartbeat /fail "$summary"

# Deliberately exit 0 after reporting: the sweep did its job. A non-zero exit
# would trip the EXIT trap into a second /fail and put a scary line in cron's
# mail for a condition already reported properly.
exit 0
