#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# reconciliation-check: the nightly sweep, which now has two things to report
#
# WHY THIS EXISTS
#   A quarantined game is not, by itself, an emergency: the provider revises
#   play-by-play for days after a game is final, and a game that does not
#   reconcile tonight often reconciles by itself later — the 2026-08-07 game
#   healed its own missing-id defect within hours. So quarantine is reported on
#   the site and logged by the ingestor, and nothing here pages anyone about it.
#
#   Two cases are worth waking somebody for, and after ADR-0011 they are
#   different enough that they are reported separately.
#
#   PAST THE WINDOW is the terminal case. Capture stops listening to a game
#   `Capture__ReconciliationDays` after it completes, and once it has stopped, no
#   correction the provider ever publishes will be captured. A game still
#   quarantined at that point is not waiting for anything, and the only remaining
#   fix is a parser change made against snapshots already in the Archive. It is
#   invisible otherwise: nothing errors, nothing stops, the site just quietly
#   holds a game back forever.
#
#   UNATTRIBUTED is the new one (#169, ADR-0011's fifth decision). A disagreement
#   whose cause `QuarantineCauses` cannot attribute — a bare `derived 9, boxscore
#   6`, or team totals that disagree without naming a player — used to be caught
#   by the archive gate, which refused to ship until somebody worked it out.
#   ADR-0011 narrows that gate to the shapes attributable to this site's own
#   reading, so the ambiguous ones pass, and their figures publish as the
#   league's while nobody has established whose reading is wrong. That is
#   deliberate; what is not acceptable is nobody being told. This sweep is then
#   the only thing that says so, for roughly half of all real disagreements, and
#   it looks for them on every game, window or no window — waiting cannot fix a
#   parser.
#
#   The narrowing itself is issue #168's and lands beside this. This half is
#   written to be correct either way: while the gate is still wide, an
#   unattributed disagreement is reported here *and* blocks the deploy, which is
#   noisier than the end state and never quieter.
#
# WHY TWO SWITCHES AND NOT ONE
#   This was the open question in #169 and the answer is two, one per finding.
#
#   `heartbeat /fail` holds a switch down until a later run finds nothing, which
#   is right for both findings on their own: neither condition clears by itself.
#   But healthchecks.io notifies on a *change of status*, not on a ping — a
#   /fail against a check that is already down mails nobody. This project has
#   been bitten by that twice already: the quarantine switch hit it, and
#   `quarantine-stall-alert.sh` re-arms green-then-red on every alert because of
#   it.
#
#   Share one switch and the arithmetic is: a past-window game is a standing
#   condition that can sit there for weeks (`dtksss0az7dpa97f` and
#   `mksw641s8uwrx6vp` sat there for most of August), it holds the switch down,
#   and every unattributed finding arriving underneath it is silent. That
#   inverts the two in exactly the wrong direction. Past the window is the
#   *quiet* one — it says the provider has stopped correcting a game, which is a
#   curation decision nobody has to make tonight. Unattributed is the loud one —
#   it says a parser bug may have shipped, and after ADR-0011 nothing else in
#   the system is going to say it.
#
#   Re-arming a single switch (green, then red, on every finding, the way
#   quarantine-stall-alert.sh does) was the alternative that keeps one switch
#   and dodges the masking. Rejected: this sweep's findings are standing
#   conditions rather than events, so re-arming would mail every night about the
#   same unfixable game, and a switch that mails nightly about something nobody
#   can act on today is how people learn to ignore the one that matters — the
#   same argument deploy/MONITORING.md makes for the access-log pull having no
#   switch at all.
#
#   The cost of two is one more check to create by hand, one more line in
#   reconciliation.env, and two alerts instead of one on a night the whole run
#   fails. That last is accepted deliberately: a run that died found neither
#   thing, and a switch left green after a crash means "nothing was looked at"
#   while showing "all clear".
#
#   Both switches are pinged on every run, green or red, so both remain
#   dead-man's switches for a sweep that stops sweeping. And each finding's
#   summary opens with which finding it is, because ADR-0011 asks for wording
#   that separates them and because a body is all healthchecks.io quotes.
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

load_env DRY_RUN RECONCILIATION_HEALTHCHECK_URL UNATTRIBUTED_HEALTHCHECK_URL \
    POSTGRES_CONTAINER RECONCILIATION_DAYS
DRY_RUN="${DRY_RUN:-0}"

CONTAINER="${POSTGRES_CONTAINER:-wpbl-postgres-1}"
DB="${POSTGRES_DB:-wpbl}"
DB_USER="${POSTGRES_USER:-wpbl}"
# Must match Capture__ReconciliationDays on this box, which is what actually
# decides when listening stops. Kept as its own setting rather than read out of
# capture.env so this script needs no access to capture's credentials; the two
# are checked against each other in deploy/MONITORING.md.
DAYS="${RECONCILIATION_DAYS:-12}"

# The reason-string fragments `QuarantineCauses.Classify` attributes on — three
# wordings that say the defect is this site's reading, three that say it is the
# feed's. A game carrying any of them has a cause; a game carrying none of them
# is the unattributed finding.
#
# Written out here because this script is SQL and cannot call the classifier.
# That duplication cannot fail loudly on its own — a renamed fragment would not
# error, it would silently reclassify — so ReconciliationSweepTests asserts every
# string below still appears in src/WpblStats.Core/Curation/QuarantineCauses.cs.
# Keep the array literal one fragment per line in single quotes; that test parses
# it.
#
# `team totals` is deliberately absent. It classifies to prose, but the prose
# says a play "was read wrong without it being clear which" — it attributes to
# no party, and ADR-0011 leaves it out of the narrowed archive gate, so this
# sweep is the only thing that will ever mention it.
ATTRIBUTED_FRAGMENTS=(
    'matches no rostered player'
    'is on neither roster'
    'no boxscore entry'
    'no description and no batter'
    'published a corrupted clause'
    'carries a stat line but no id'
)

# Which switch a report goes to. archive-lib's heartbeat() reads one global
# HEARTBEAT_URL, and this is the only script with two switches, so the swap
# happens here rather than in the shared library.
#
# The "nothing is watching this job" latch is swapped with it. That latch exists
# so the warning is said once per run; one latch shared across two switches would
# let the first switch's message stand for both, and an unconfigured second
# switch would then be silent about being unconfigured — a watcher that looks
# installed and is not, which is the failure this whole file is about.
ping_switch() {
    local switch="$1" suffix="$2" body="${3:-}"
    local url_var
    case "$switch" in
        sweep)        url_var=RECONCILIATION_HEALTHCHECK_URL ;;
        unattributed) url_var=UNATTRIBUTED_HEALTHCHECK_URL ;;
        *)            fail "unknown switch '$switch'" ;;
    esac

    local latch_var="ABSENCE_LOGGED_$url_var"
    HEARTBEAT_URL="${!url_var:-}"
    HEARTBEAT_URL_NAME="$url_var"
    HEARTBEAT_ABSENCE_LOGGED="${!latch_var:-}"
    heartbeat "$suffix" "$body"
    printf -v "$latch_var" '%s' "${HEARTBEAT_ABSENCE_LOGGED:-}"
}

# Armed before the environment is checked, not after: a stack that is down is
# exactly the run the switches must hear about, and a trap installed below these
# checks would let that exit silently and wait on the grace period instead.
# Both switches, because a run that died looked for neither finding.
crashed() {
    local rc="$1"
    local body="The nightly reconciliation sweep exited $rc without finishing, so neither
finding was looked for tonight. Nothing here says anything about whether
either condition is present. See /var/log/wpbl-reconciliation.log on the
droplet."
    ping_switch sweep /fail "$body"
    ping_switch unattributed /fail "$body"
}

trap 'rc=$?; [ "$rc" -eq 0 ] || crashed "$rc"; exit "$rc"' EXIT

command -v docker >/dev/null || fail "docker not found"
docker inspect "$CONTAINER" >/dev/null 2>&1 || fail "no container named $CONTAINER — is the stack up?"

ping_switch sweep /start
ping_switch unattributed /start

# A game ages from when it completed, falling back to its scheduled start — the
# same "ended" that Schedule.IntentFor measures the watch from, so this closes
# when capture closes. A game with neither timestamp cannot be aged and is
# counted as still open rather than guessed about.
query() {
    docker exec -i "$CONTAINER" psql -U "$DB_USER" -d "$DB" -qtAX -F'|' -v ON_ERROR_STOP=1 -c "$1"
}

ended_column="to_char(COALESCE(g.\"CompletedAt\", g.\"ScheduledStart\") AT TIME ZONE 'UTC',
                      'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"')"

sql_past_window="
SELECT g.\"ProviderId\",
       $ended_column,
       cardinality(g.\"QuarantineReasons\")
FROM \"Games\" g
WHERE cardinality(g.\"QuarantineReasons\") > 0
  AND COALESCE(g.\"CompletedAt\", g.\"ScheduledStart\") IS NOT NULL
  AND COALESCE(g.\"CompletedAt\", g.\"ScheduledStart\") < now() - (interval '1 day' * $DAYS)
ORDER BY 2;"

# Built from ATTRIBUTED_FRAGMENTS above rather than written out again, so the
# list has one home and the test that guards it has one thing to read.
#
# `strpos(reason, 'x') > 0` and not `reason LIKE '%x%'`. LIKE would give `_` and
# `%` their wildcard meaning inside a fragment, and a future fragment holding an
# `_` would then over-match silently — the exact failure mode the note above
# ATTRIBUTED_FRAGMENTS says this duplication has to be protected from, and one no
# test comparing the two files could see. strpos is a plain literal search, which
# is also precisely what QuarantineCauses does: `reason.Contains(fragment,
# StringComparison.Ordinal)`.
#
# Apostrophes are doubled rather than rejected: QuarantineCauses' prose already
# contains "a player's name", so a fragment acquiring one is a question of when.
attributed=""
for fragment in "${ATTRIBUTED_FRAGMENTS[@]}"; do
    [ -z "$attributed" ] || attributed="$attributed
         OR "
    attributed="${attributed}strpos(reason, '${fragment//\'/\'\'}') > 0"
done

# No window clause, on purpose: an unattributed disagreement is not waiting for
# a provider correction, so a game one day old is as much a finding as one a
# month old. The first reason is carried into the alert because the shape is
# where whoever reads it starts.
#
# This reproduces QuarantineCauses.Classify and not .Explain: Explain overlays a
# curated note keyed on the game id, so a game somebody has already worked out by
# hand would still be reported here as unattributed. The Notes map is empty today
# and has held exactly one entry ever, so this is latent rather than wrong — but
# it is the thing to fix first if notes come back.
#
# `|` is the field separator psql is called with and a newline ends a row, so a
# reason carrying either would split into columns that are not there. Neither has
# ever appeared in one; stripping them costs nothing and does not depend on that
# holding. CR as well as LF, or a stray carriage return rides into the body.
sql_unattributed="
SELECT g.\"ProviderId\",
       $ended_column,
       cardinality(g.\"QuarantineReasons\"),
       translate(g.\"QuarantineReasons\"[1], '|' || chr(10) || chr(13), '/  ')
FROM \"Games\" g
WHERE cardinality(g.\"QuarantineReasons\") > 0
  AND NOT EXISTS (SELECT 1
                  FROM unnest(g.\"QuarantineReasons\") AS reason
                  WHERE $attributed)
ORDER BY 2 NULLS LAST, 1;"

sql_quarantined_total="SELECT count(*) FROM \"Games\" WHERE cardinality(\"QuarantineReasons\") > 0;"

# Every query before any ping, so a database that goes away halfway through
# leaves both switches saying the same thing rather than one green and one red.
# A missing or renamed column stops psql under ON_ERROR_STOP and lands here,
# which is what keeps a schema change from turning this sweep quietly clean.
total="$(query "$sql_quarantined_total")" || fail "could not query the database"
past_window="$(query "$sql_past_window")" || fail "could not query the database"
unattributed_rows="$(query "$sql_unattributed")" || fail "could not query the database"

rows() { printf '%s' "$1" | grep -c . || true; }

report_past_window() {
    local summary detail="" provider_id ended reasons line count

    if [ -z "$past_window" ]; then
        if [ "$total" = "0" ]; then
            summary="PAST WINDOW — none. No quarantined games."
        else
            summary="PAST WINDOW — none. $total quarantined, all still inside the ${DAYS}-day watch window."
        fi
        log "$summary"
        ping_switch sweep "" "$summary"
        return
    fi

    # Named individually: the point of the alert is to say which game, and "one
    # game" would send whoever reads it back to the site to find out.
    while IFS='|' read -r provider_id ended reasons; do
        [ -n "$provider_id" ] || continue
        line="$provider_id (ended ${ended:-unknown}, $reasons discrepancies) https://wpblstats.com/games/$provider_id"
        log "PAST WINDOW: $line"
        detail="${detail}${line}"$'\n'
    done <<< "$past_window"

    count="$(rows "$past_window")"
    summary="PAST WINDOW — $count game(s) still quarantined after the ${DAYS}-day watch window closed.
Capture has stopped listening to them, so no correction the provider publishes can reach
them; the only repair left is a parser change against snapshots already in the Archive.

$detail
Of $total quarantined in total. See https://wpblstats.com/quarantine"

    log "reporting $count game(s) past the window"
    # /fail rather than a plain ping: this is the alert, not the heartbeat. The
    # switch is then down until a later run finds nothing, which is the right
    # behaviour — the condition does not clear on its own.
    ping_switch sweep /fail "$summary"
}

report_unattributed() {
    local summary detail="" provider_id ended reasons shape line count

    if [ -z "$unattributed_rows" ]; then
        if [ "$total" = "0" ]; then
            summary="UNATTRIBUTED — none. No game disagrees with the official box score."
        else
            summary="UNATTRIBUTED — none. Every one of the $total disagreements on record is attributed, to this site's reading or to the feed."
        fi
        log "$summary"
        ping_switch unattributed "" "$summary"
        return
    fi

    while IFS='|' read -r provider_id ended reasons shape; do
        [ -n "$provider_id" ] || continue
        line="$provider_id (ended ${ended:-unknown}, $reasons discrepancies) https://wpblstats.com/games/$provider_id
    first shape: $shape"
        log "UNATTRIBUTED: $provider_id — $shape"
        detail="${detail}${line}"$'\n'
    done <<< "$unattributed_rows"

    count="$(rows "$unattributed_rows")"
    # Says what to do, because this is the finding that means the parser and not
    # the provider, and after ADR-0011 it is the only notice that a parser bug
    # shipped.
    summary="UNATTRIBUTED — $count game(s) disagree with the official box score with no cause established.
This site may be misreading them, and their figures are publishing as the league's
meanwhile. Nothing else reports this: ADR-0011 narrowed the archive gate to the shapes
attributable to this site's reading, and these carry no attribution at all. Go and look
at the parser.

$detail
Of $total disagreements on record. See https://wpblstats.com/quarantine"

    log "reporting $count game(s) with an unattributed disagreement"
    ping_switch unattributed /fail "$summary"
}

report_past_window
report_unattributed

# Deliberately exit 0 after reporting: the sweep did its job. A non-zero exit
# would trip the EXIT trap into a second /fail on both switches and put a scary
# line in cron's mail for conditions already reported properly.
exit 0
