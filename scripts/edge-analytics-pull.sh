#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# edge-analytics-pull: keep Cloudflare's per-route detail past its 8-day window
#
# WHY THIS EXISTS
#   Cloudflare's Free plan keeps 8 days of detail and 365 days of zone totals
#   with no path dimension at all. Since #93 put HTML behind the edge cache, a
#   cached page view leaves no line in the origin access log either
#   (deploy/ANALYTICS.md, "The edge cache changed what the origin log is").
#   So detailed readership older than 8 days exists nowhere — not at the edge,
#   not at the origin, not here. This is the job that fixes that, and the loss it
#   prevents is permanent and daily.
#
#   Read scripts/access-log-pull.sh's header first: this is its sibling and its
#   reasoning is the model. Two parts of it deliberately do NOT carry over, and
#   both are spelled out below so nobody arrives later and "fixes" the
#   inconsistency between two jobs that look like they should match.
#
# PULL, NOT PUSH — but here that is NOT an argument about evidence
#   access-log-pull.sh runs on Homelab because a log the logged machine can edit
#   is not evidence: the droplet must not be able to reach back and rewrite the
#   record of what it did. None of that applies here. The source is Cloudflare's
#   API, not the droplet; the droplet cannot write to this store either way, and
#   it is not the thing being observed.
#
#   The reason this runs on Homelab is narrower and entirely about the token.
#   Analytics credentials do not belong on an internet-facing box. The zone-
#   scoped token this uses is read-only, but the store it feeds will eventually
#   want an account-scoped one, and the machine that holds the long copy is the
#   machine that should hold the key to fill it. Nothing on the droplet is
#   involved in this job at all.
#
# IT IS NOT SELF-HEALING FOR LONG, SO IT GETS A DEAD-MAN'S SWITCH
#   access-log-pull.sh argues it needs no switch because the droplet still holds
#   30 days and tomorrow's run collects them — and it names its own expiry:
#   "shorten roll_keep_for and this needs a switch." An 8-day source window is
#   that case, arriving from the other direction.
#
#   The switch alerts on THREE CONSECUTIVE MISSES, not one. This job gap-fills
#   the whole retention window on every run (see BACKFILL below), so a single
#   missed night is genuinely recoverable — tomorrow's run still collects it. The
#   margin is real but finite, and three misses is where it starts being spent
#   rather than merely dipped into. A switch that fires for something the next
#   run repairs is a switch people learn to acknowledge without reading.
#
#   Mechanically that is a cron schedule of `0 6 * * *` with a 50-hour grace:
#   48 hours to let two whole slots pass unremarked, plus the same 2 hours the
#   other nightly checks allow for a run to finish. See deploy/MONITORING.md.
#   Set EDGE_ANALYTICS_HEALTHCHECK_URL in .env.
#
# clientIP IS NEVER WRITTEN — the same kind of warning as "NO --delete, EVER"
#   Series (ii) reads the RAW request dataset, so the visitor's address is one
#   field name away at every moment. It stays out of the GraphQL projection
#   entirely: not requested, not received, not held in memory, not written. The
#   file holds counts.
#
#   The failure mode is specific and predictable: a future session adds clientIP
#   to the projection to debug a query, gets its answer, and does not take it out
#   again — and this store, which has no retention policy because it holds no
#   personal data, silently becomes one that needs one. The origin access log is
#   where visitor addresses live, with 30 days on the droplet and a decision
#   written down about why (deploy/ANALYTICS.md, "Visitor addresses, and how long
#   we keep them"). Debug against that, or against a scratch file in /tmp. Not
#   here.
#
# THE TWO SERIES
#   (i) readership — httpRequestsAdaptiveGroups, clientRequestPath x cacheStatus.
#       Grouped at the source, so no visitor-level data is ever in the response.
#       This is the miss-rate denominator: it says both how often a route was
#       read and how much of that reading the origin log could see.
#
#       It has NO truncation guard, and that is a decision rather than an
#       oversight. Its cardinality is bounded by the route list — 177 rows for
#       2026-08-12 against a 10,000 cap — and the route list grows with the
#       league's players, not with traffic. A day that approached the cap would
#       be a day something else had gone badly wrong.
#
#  (ii) crawlers — who is asking, and how much. clientAsn is authz-denied on the
#       GROUPED dataset for this zone (verified 2026-08-13; deploy/ANALYTICS.md),
#       so this one reads raw httpRequestsAdaptive and does the grouping here, to
#       clientAsn x clientASNDescription x userAgent -> count.
#
#       It is deliberately NOT paired with clientRequestPath. The question this
#       series answers is who and how much, not which page — series (i) already
#       answers that — and the pairing is exactly what would multiply the
#       cardinality into the cap.
#
#       It DOES get a truncation guard, because raw rows scale with traffic:
#       error and write nothing if the response comes back at >= 90% of the
#       limit. Not at equality. These datasets are adaptively sampled, so a
#       truncated day lands *near* the cap without necessarily touching it, and
#       9,000 rows is already a day whose long tail is a guess. A partial day
#       stored silently is worse than a missing one: the missing one trips the
#       switch above and gets re-pulled, and the partial one becomes a
#       permanently wrong number that nobody ever re-derives.
#
# ONE FILE PER (DATASET, DAY), AND WHY THERE IS NO .duckdb HERE
#   <dataset>-<YYYY-MM-DD>.ndjson.gz, gzipped NDJSON, one UTC day per file, read
#   by globbing the directory — the same shape deploy/ANALYTICS.md already uses
#   for the access log. An API pull appends where rsync mirrors, so a single
#   growing file would double-count every re-run unless something merged it. A
#   file per day makes a re-run an overwrite of exactly one day instead.
#
#   That overwrite is byte-for-byte: rows are sorted with LC_ALL=C and gzip is
#   given -n so no mtime lands in the header. Re-running a day that has not
#   changed at the source produces an identical file, which is what makes "just
#   run it again" a safe instinct rather than a thing to think about first.
#
# BACKFILL, AND WHAT IS ALREADY LOST
#   Every run walks the last EDGE_ANALYTICS_DAYS complete UTC days (7 by default)
#   and pulls the ones the store is missing, so the first run backfills and every
#   later run repairs whatever the nights before it dropped. Seven is not a
#   preference: `notOlderThan` is 691200 seconds and the cutoff is a ROLLING
#   TIMESTAMP, not a calendar boundary, so at any hour of the day the oldest
#   *complete* UTC day still inside the window is today-minus-7. Asking for
#   today-minus-8 returns a `quota` error rather than a short answer.
#
#   2026-08-06 through 2026-08-10 are gone and are not coming back — they expired
#   before this job existed, and no earlier session pulled them. 2026-08-11
#   survives only as 12:00Z-24:00Z, rescued by hand hours before it expired; it
#   was converted into this store's format and is the one day here that is not a
#   whole day. Both facts are recorded in the store's own README.md and in
#   deploy/ANALYTICS.md, because a partial day that looks like a whole one is the
#   thing this script's truncation guard exists to prevent, and it would be
#   perverse to let one in through the back door unlabelled.
#
# TRAPS, ALL OF WHICH HAVE COST TIME BEFORE (deploy/ANALYTICS.md has the full list)
#   - 1-day maximum query span on both adaptive datasets. One call per day,
#     always; a wider filter fails rather than truncating.
#   - datetime_lt needs a ZERO-PADDED day. Computing tomorrow arithmetically
#     yields `2026-08-7`, which the API rejects as `not an iso8601 time` — an
#     error that reads as a malformed timestamp and sends you to the wrong end of
#     the string. `date -u -d "$day + 1 day" +%F` is used here for exactly this.
#   - sampleInterval is NOT a field on httpRequestsAdaptive. Asking for it fails
#     the whole query with `unknown field` rather than omitting it. The datasets
#     are sampled and wanting the rate is the natural instinct; it is not
#     available, and the counts here carry that caveat unresolved.
#   - The zone-scoped token at ~/.config/wpbl/cf-analytics.token is sufficient
#     for both series. The account token is a different credential for a
#     different question and this job must not start needing it.
#
# USAGE
#   ./scripts/edge-analytics-pull.sh
#   DRY_RUN=1 ./scripts/edge-analytics-pull.sh          # say what it would fetch
#   EDGE_ANALYTICS_REDO=1 ./scripts/edge-analytics-pull.sh   # re-pull days present
#   EDGE_ANALYTICS_DAYS=3 ./scripts/edge-analytics-pull.sh   # shorter window
#
# CRON (06:00 daily — after archive-pull's 04:30, the sibling repo's 05:00 and
# access-log-pull's 05:30; 06:00 local is 13:00Z, so yesterday UTC is complete):
#   0 6 * * * ~/wpbl-stats/scripts/edge-analytics-pull.sh >> $WPBL_DATA_ROOT/backups/wpbl-edge/pull.log 2>&1
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_NAME=edge-analytics-pull
# shellcheck source=archive-lib.sh
source "$(dirname "${BASH_SOURCE[0]}")/archive-lib.sh"

LOCKFILE="${EDGE_ANALYTICS_LOCKFILE:-/tmp/wpbl-edge-analytics-pull.lock}"

# Before the lock, so that failing to take it can still be reported: a night this
# job never starts is precisely what the switch exists to notice.
load_env DRY_RUN EDGE_ANALYTICS_DEST EDGE_ANALYTICS_DAYS EDGE_ANALYTICS_REDO \
         EDGE_ANALYTICS_ZONE EDGE_ANALYTICS_TOKEN_FILE EDGE_ANALYTICS_HEALTHCHECK_URL
DRY_RUN="${DRY_RUN:-0}"

DEST="${EDGE_ANALYTICS_DEST:-$WPBL_DATA_ROOT/backups/wpbl-edge}"
DAYS="${EDGE_ANALYTICS_DAYS:-7}"
REDO="${EDGE_ANALYTICS_REDO:-0}"
ZONE="${EDGE_ANALYTICS_ZONE:-82db33ccc719a5413dbb5be2c4f8e86f}"
TOKEN_FILE="${EDGE_ANALYTICS_TOKEN_FILE:-$HOME/.config/wpbl/cf-analytics.token}"

# Which switch this job reports to. Each unattended job has its own, so "the edge
# pull stopped" and "the Archive pull stopped" are different alerts.
HEARTBEAT_URL="${EDGE_ANALYTICS_HEALTHCHECK_URL:-}"
HEARTBEAT_URL_NAME=EDGE_ANALYTICS_HEALTHCHECK_URL

GRAPHQL_URL="${EDGE_ANALYTICS_GRAPHQL_URL:-https://api.cloudflare.com/client/v4/graphql}"

# maxPageSize on both datasets, asked of the API rather than guessed (the
# `settings` query in deploy/ANALYTICS.md). The guard fires at 90% of it.
PAGE_LIMIT=10000
TRUNCATION_FLOOR=$(( PAGE_LIMIT * 90 / 100 ))

# --- Single instance --------------------------------------------------------
# A run that overruns into the next night must not be joined by a second one
# writing the same day's file. -n rather than -w: the next night is soon enough,
# and the window is 8 days wide.
if [ "${EDGE_ANALYTICS_LOCKED:-0}" != "1" ]; then
    export EDGE_ANALYTICS_LOCKED=1
    status=0
    /usr/bin/flock -n -E 75 "$LOCKFILE" "$0" "$@" || status=$?
    if [ "$status" -eq 75 ]; then
        heartbeat /fail
        fail "a previous pull is still running (holds $LOCKFILE)"
    fi
    exit "$status"
fi

command -v jq >/dev/null || fail "jq not found — sudo apt-get install jq"
command -v curl >/dev/null || fail "curl not found"

[ -r "$TOKEN_FILE" ] \
    || fail "no readable Cloudflare Analytics token at $TOKEN_FILE — see deploy/ANALYTICS.md; the Terraform token has no analytics scope"
TOKEN="$(tr -d '[:space:]' < "$TOKEN_FILE")"
[ -n "$TOKEN" ] || fail "$TOKEN_FILE is empty"

# Only the leaf is ours to create. `mkdir -p` on the whole path would, with
# $WPBL_DATA_ROOT unmounted, build the tree on the root disk and quietly write the long
# copy to the one disk it is not supposed to be on.
[ -d "$(dirname "$DEST")" ] \
    || fail "$(dirname "$DEST") does not exist — is the disk holding it mounted?"
mkdir -p "$DEST" || fail "cannot create $DEST"

TMPDIR_RUN="$(mktemp -d "${TMPDIR:-/tmp}/edge-analytics.XXXXXX")"
trap 'rm -rf "$TMPDIR_RUN"' EXIT

# --- Talking to the API -----------------------------------------------------
# One call, one day, one dataset. Cloudflare answers 200 with a populated
# `errors` array for a query it understood and refused, so the HTTP status is
# only half the check — an unchecked body is how a `quota` refusal becomes an
# empty file.
#
# $1 is the GraphQL query, $2 the file to leave the response in.
cf_graphql() {
    local query="$1" out="$2" body

    body="$(jq -cn --arg q "$query" '{query: $q}')"

    curl -fsS -m 120 --retry 3 --retry-delay 5 \
        -X POST "$GRAPHQL_URL" \
        -H "Authorization: Bearer $TOKEN" \
        -H 'Content-Type: application/json' \
        --data "$body" -o "$out" \
        || { log "ERROR: the GraphQL call itself failed (network, or the token was rejected)"; return 1; }

    local errs
    errs="$(jq -r 'if (.errors // empty | length) > 0 then (.errors | map(.message // (.|tostring)) | join("; ")) else "" end' "$out" 2>/dev/null)" \
        || { log "ERROR: the response was not JSON"; return 1; }
    if [ -n "$errs" ]; then
        log "ERROR: Cloudflare refused the query: $errs"
        return 1
    fi

    # An empty `zones` array means the token cannot see this zone, which is a
    # different problem from a quiet day and must not be read as one.
    local zones
    zones="$(jq -r '.data.viewer.zones | length' "$out" 2>/dev/null || echo 0)"
    [ "$zones" = "1" ] \
        || { log "ERROR: the response held $zones zones — is $ZONE right, and does the token cover it?"; return 1; }
}

# --- The two series ---------------------------------------------------------
# $1 is the day (YYYY-MM-DD), $2 the following day. Both are produced by `date`
# and are therefore zero-padded; see the traps in the header.
readership_query() {
    printf '{ viewer { zones(filter: {zoneTag: "%s"}) { httpRequestsAdaptiveGroups(limit: %d, filter: {datetime_geq: "%sT00:00:00Z", datetime_lt: "%sT00:00:00Z"}) { count dimensions { clientRequestPath cacheStatus } } } } }' \
        "$ZONE" "$PAGE_LIMIT" "$1" "$2"
}

# No clientIP. No clientRequestPath. See the header; these are the lines people
# add "just to check something".
crawlers_query() {
    printf '{ viewer { zones(filter: {zoneTag: "%s"}) { httpRequestsAdaptive(limit: %d, filter: {datetime_geq: "%sT00:00:00Z", datetime_lt: "%sT00:00:00Z"}) { clientAsn clientASNDescription userAgent } } } }' \
        "$ZONE" "$PAGE_LIMIT" "$1" "$2"
}

# Sorted with LC_ALL=C and gzipped with -n, then moved into place, so that a
# re-run of an unchanged day is byte-for-byte identical and a run interrupted
# half-way leaves the previous day's file intact rather than a truncated one.
write_series() {
    local dataset="$1" day="$2" rows="$3"
    # Its own statement, not a fourth name on the `local` above: bash expands the
    # whole command line before the builtin assigns anything, so a `local` that
    # refers to a name it is itself declaring reads it as unset — which under
    # `set -u` aborts the run rather than producing a wrong path.
    local final="$DEST/$dataset-$day.ndjson.gz"
    LC_ALL=C sort < "$rows" | gzip -9n > "$final.part" \
        || { rm -f "$final.part"; return 1; }
    mv -f "$final.part" "$final"
}

pull_readership() {
    local day="$1" next="$2" resp="$TMPDIR_RUN/readership.json" rows="$TMPDIR_RUN/readership.ndjson"

    cf_graphql "$(readership_query "$day" "$next")" "$resp" || return 1

    jq -c --arg d "$day" '
        .data.viewer.zones[0].httpRequestsAdaptiveGroups[]
        | {date: $d, path: .dimensions.clientRequestPath, cacheStatus: .dimensions.cacheStatus, count: .count}
    ' "$resp" > "$rows" || { log "ERROR: could not project the readership response"; return 1; }

    local n
    n=$(wc -l < "$rows")
    # A zone answering UptimeRobot every five minutes cannot have a day with no
    # requests in it, so zero rows is a broken query rather than a quiet day —
    # the same reasoning as access-log-pull.sh checking access.log is non-empty.
    [ "$n" -gt 0 ] || { log "ERROR: readership $day came back with no rows at all — that is not a quiet day, it is a broken pull"; return 1; }

    write_series readership "$day" "$rows" || return 1
    log "  readership $day: $n rows"
}

pull_crawlers() {
    local day="$1" next="$2" resp="$TMPDIR_RUN/crawlers.json" rows="$TMPDIR_RUN/crawlers.ndjson"

    cf_graphql "$(crawlers_query "$day" "$next")" "$resp" || return 1

    local raw
    raw=$(jq -r '.data.viewer.zones[0].httpRequestsAdaptive | length' "$resp") \
        || { log "ERROR: could not read the raw crawler response"; return 1; }

    # The guard. Nothing is written for a day that may be truncated — see the
    # header: a partial day stored silently outlives everyone who could correct
    # it, and a missing one comes back on the next run or trips the switch.
    if [ "$raw" -ge "$TRUNCATION_FLOOR" ]; then
        log "ERROR: crawlers $day returned $raw raw rows, at or past $TRUNCATION_FLOOR (90% of the $PAGE_LIMIT cap) — the day may be truncated, so nothing was written for it. Splitting the day into narrower datetime windows is the fix; raising the limit is not, the cap is the API's."
        return 1
    fi
    [ "$raw" -gt 0 ] || { log "ERROR: crawlers $day came back with no rows at all — that is not a quiet day, it is a broken pull"; return 1; }

    jq -c --arg d "$day" '
        .data.viewer.zones[0].httpRequestsAdaptive
        | group_by([.clientAsn, .clientASNDescription, .userAgent])
        | .[]
        | {date: $d, asn: .[0].clientAsn, asnDescription: .[0].clientASNDescription, userAgent: .[0].userAgent, count: length}
    ' "$resp" > "$rows" || { log "ERROR: could not aggregate the crawler response"; return 1; }

    write_series crawlers "$day" "$rows" || return 1
    log "  crawlers $day: $raw raw requests -> $(wc -l < "$rows") groups"
}

# --- The walk ---------------------------------------------------------------
heartbeat /start

TODAY_UTC="$(date -u +%F)"
failed=0
fetched=0
skipped=0

# `${DRY_RUN:+...}` would be wrong here: DRY_RUN=0 is set and non-empty, so it
# would label every real run a dry one.
LABEL=""
[ "$DRY_RUN" != "1" ] || LABEL=" (dry run)"

log "walking the last $DAYS complete UTC days into $DEST$LABEL"

for ((back = DAYS; back >= 1; back--)); do
    day="$(date -u -d "$TODAY_UTC -$back days" +%F)"
    next="$(date -u -d "$TODAY_UTC -$((back - 1)) days" +%F)"

    have_r=0; [ -f "$DEST/readership-$day.ndjson.gz" ] && have_r=1
    have_c=0; [ -f "$DEST/crawlers-$day.ndjson.gz" ] && have_c=1

    if [ "$REDO" != "1" ] && [ "$have_r" = 1 ] && [ "$have_c" = 1 ]; then
        skipped=$((skipped + 1))
        continue
    fi

    if [ "$DRY_RUN" = "1" ]; then
        log "would fetch $day (readership held: $have_r, crawlers held: $have_c)"
        fetched=$((fetched + 1))
        continue
    fi

    log "$day:"
    if [ "$REDO" = "1" ] || [ "$have_r" = 0 ]; then
        pull_readership "$day" "$next" || failed=$((failed + 1))
    fi
    if [ "$REDO" = "1" ] || [ "$have_c" = 0 ]; then
        pull_crawlers "$day" "$next" || failed=$((failed + 1))
    fi
    fetched=$((fetched + 1))
done

if [ "$DRY_RUN" = "1" ]; then
    log "done (dry run) — $fetched day(s) would be fetched, $skipped already held"
    exit 0
fi

# --- Did it actually arrive? ------------------------------------------------
# The store's own count, not this run's: a night with nothing to do is normal,
# and a night that quietly wrote nothing into an empty directory is not.
held_r=$(find "$DEST" -maxdepth 1 -name 'readership-*.ndjson.gz' | wc -l)
held_c=$(find "$DEST" -maxdepth 1 -name 'crawlers-*.ndjson.gz' | wc -l)
log "store holds $held_r readership day(s) and $held_c crawler day(s), $(du -sh "$DEST" | cut -f1) on disk"

if [ "$failed" -gt 0 ]; then
    heartbeat /fail
    fail "$failed of this run's fetches failed — see the errors above. Days that succeeded are on disk; the next run retries the rest while they are still inside the 8-day window."
fi

[ "$held_r" -gt 0 ] && [ "$held_c" -gt 0 ] \
    || { heartbeat /fail; fail "$DEST holds no files after a clean run — the destination or the query is wrong"; }

heartbeat
log "done — $fetched day(s) fetched, $skipped already held"
