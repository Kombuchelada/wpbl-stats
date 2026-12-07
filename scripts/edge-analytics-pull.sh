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
#   The switch alerts on THREE CONSECUTIVE MISSES, not one. The two Cloudflare
#   series gap-fill the whole retention window on every run (see BACKFILL below),
#   so a single missed night is genuinely recoverable — tomorrow's run still
#   collects it. The margin is real but finite, and three misses is where it
#   starts being spent rather than merely dipped into. A switch that fires for
#   something the next run repairs is a switch people learn to acknowledge
#   without reading.
#
#   THE FRESHNESS SERIES BREAKS THAT ARGUMENT AND KEEPS THE SETTING ANYWAY.
#   Series (iii) is a snapshot of the moment it runs, and the moment does not come
#   back: `game.Settled` is computed from the row as it stands and nothing keeps a
#   transition history, so a night with no snapshot is a hole no later run can
#   fill (#119). Three misses therefore costs up to two permanently missing days
#   here while costing the other two series nothing.
#
#   That is a trade, not an oversight, and the alternative is worse: a second
#   switch on the same nightly job fires for the same silence, so the first alert
#   people learn to acknowledge is also the one they need. One switch, tuned for
#   the failure that is actually likely (the job stops), and a known cost of two
#   days for the failure that is rare. If snapshots ever become the point of this
#   job rather than a passenger on it, split the job before splitting the switch.
#   deploy/MONITORING.md says the same thing where the grace is documented.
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
# THE THREE SERIES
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
# (iii) freshness — `path -> tier`, one row per page, from the site itself (#119).
#       The other half of what #120 has to join: (i) says how much each path was
#       read, this says what the site would have been willing to cache it for.
#       Nothing else can answer it after the fact — see the clock on it below.
#
#       NOT FROM CLOUDFLARE AND NOT FROM POSTGRES. It is one GET against the web
#       process's admin listener, run on the droplet over SSH:
#
#           ssh deploy@wpbl-stats-1 curl http://127.0.0.1:8081/internal/page-freshness
#
#       The authority ladder is the point, and it is the same argument this file's
#       sibling makes about connecting as `deploy` rather than root. A Postgres
#       connection from Homelab was rejected on the ticket: this job's question is
#       a few hundred strings and a database credential answers a great deal more
#       than that, forever, from a machine that has no other reason to hold one.
#       `docker exec` on the box needs the docker group, which is root by another
#       name. What is left is a read-only HTTP GET, over an SSH login this laptop
#       already has for the access-log pull, against a socket bound to the
#       droplet's loopback (deploy/docker-compose.prod.yml).
#
#       It is on the ADMIN LISTENER rather than the site for two reasons that are
#       the ticket rather than a detail: the tiering scheme is the site's own
#       caching policy and does not become public, and a listener no Caddy site
#       block covers stays out of the access log by construction rather than by a
#       filter someone could remove (deploy/Caddyfile). The same argument is why
#       there is no response header carrying the tier.
#
#       THE RESPONSE IS STORED VERBATIM. The site emits the rows sorted by path
#       with a `date` on each, so there is nothing here to sort, group or
#       reshape — this job gzips exactly what it was handed. The day-file is named
#       from the `date` the rows carry rather than from this machine's clock, so a
#       run either side of midnight UTC files the day that was actually measured.
#
#       IT DOES NOT BACKFILL, AND CANNOT. See the switch section above: a night
#       without a snapshot is a permanent hole, so unlike (i) and (ii) a re-run
#       tomorrow repairs nothing. A day already held is left alone — the first
#       snapshot of a day is the one kept — and EDGE_ANALYTICS_REDO overwrites it
#       with the current state, which is a different measurement wearing the same
#       date. Use that flag on this series only when today's file is known bad.
#
#       UNTIL THE ENDPOINT DEPLOYS, THE FETCH IS REFUSED, and this job treats that
#       as a skip rather than a failure — the site deploys from main and #119
#       landed on a branch. Two symptoms, one meaning: a stack that predates the
#       change binds 8080 alone, so curl gets a refused connection (exit 7), while
#       a stack that binds the port but runs an older image answers 404. A skip
#       that lasts forever is exactly the silent success the switch cannot see,
#       though, so both have the same expiry:
#       EDGE_ANALYTICS_FRESHNESS_DEPLOYED_BY (2026-09-19). After that date a 404
#       is an error like any other and trips the switch. Move the date only with a
#       reason; deleting it turns this series into one that never has to work.
#
# WHERE THE STORE LIVES: UNDER THE VAULT'S CONTRACT, NOT UNDER backups/
#   $WPBL_DATA_ROOT/wpbl-only/wpbl-edge. Read scripts/vault-push.sh and ADR-0009 before
#   moving it: `$WPBL_DATA_ROOT/wpbl-only/` is a contract, not a tidy folder name. Being
#   under it is the whole of what enrols a thing in the Vault — there is no
#   allow-list anywhere to add this to — and moving this destination out from
#   under it stops the only off-site copy, silently.
#
#   #118 asked for a second copy in a DigitalOcean Spaces bucket of its own, and
#   that is not what this is. ADR-0009 rejects a second Spaces bucket by name, on
#   the threat model rather than on cost: no key there can write without also
#   being able to delete, so a hostile Homelab could destroy the copy it just
#   made. The Vault's B2 key has no delete capability at all. Nothing about this
#   store argues for an exception — it holds grouped counts and no personal data
#   (see clientIP above), so it could in principle have gone in the league's own
#   bucket, but "could" is not a reason to build a second answer beside the one
#   the project already decided on.
#
#   UNTIL scripts/wizard-vault.sh HAS RUN, NOTHING SWEEPS THIS DIRECTORY. The
#   Vault is built but not deployed: no B2 bucket, no key, no cron line. So today
#   this store has exactly one copy, on one disk, exactly as it did before — what
#   the move buys is that the day the Vault is stood up, this is already in it and
#   nobody has to remember. That is the point of the contract being a directory.
#
#   THIS JOB'S OWN LOG DOES NOT GO IN THERE, and the reason is the one
#   access-log-pull.sh's header gives: the push reads the directory while this job
#   would still be appending to it, so a run that went long would leave the
#   verification comparing a file that grew mid-copy and redden a switch over a
#   copy that was fine. The cron line below writes it to
#   $WPBL_DATA_ROOT/backups/wpbl-edge/pull.log, one tree over, which is why that
#   directory still exists holding nothing else.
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
#     for both Cloudflare series. The account token is a different credential for
#     a different question and this job must not start needing it.
#   - The freshness fetch reads curl's status code off the LAST LINE of what SSH
#     hands back (`-w '\n%{http_code}\n'`), because a body and a status have to
#     come down one stream. A 404 and a 200 both leave curl exit 0 without -f, and
#     -f would throw the body away — so the code is read, not inferred.
#
# USAGE
#   ./scripts/edge-analytics-pull.sh
#   DRY_RUN=1 ./scripts/edge-analytics-pull.sh          # say what it would fetch
#   EDGE_ANALYTICS_REDO=1 ./scripts/edge-analytics-pull.sh   # re-pull days present
#   EDGE_ANALYTICS_DAYS=3 ./scripts/edge-analytics-pull.sh   # shorter window
#
# CRON (06:00 daily — after archive-pull's 04:30, the sibling repo's 05:00 and
# access-log-pull's 05:30, and before vault-push's 06:30, which copies what this
# leaves; 06:00 local is 13:00Z, so yesterday UTC is complete). The log goes one
# tree over from the store, for the reason WHERE THE STORE LIVES gives:
#
#   0 6 * * * P=~/wpbl-stats; if [ -x $P/scripts/edge-analytics-pull.sh ]; then $P/scripts/edge-analytics-pull.sh; else echo "$(date -Is) MISSING: scripts/edge-analytics-pull.sh is not in $P — is the checkout on a branch without it?"; curl -fsS -m 10 --data-raw "edge-analytics-pull.sh is missing from the checkout at $P" "$(sed -n 's/^EDGE_ANALYTICS_HEALTHCHECK_URL=//p' $P/.env)/fail"; fi >> $WPBL_DATA_ROOT/backups/wpbl-edge/pull.log 2>&1
#
#   THE `else` HALF IS NOT DECORATION — IT IS THE FIX FOR A SIX-NIGHT OUTAGE.
#   Every nightly job in this repo is invoked by absolute path into a *working
#   tree*, and a working tree is a mutable thing: this script lived only on a
#   branch, the checkout moved to another one, and the file cron was pointed at
#   ceased to exist. Six nights ran into `No such file or directory` in a log
#   nobody reads. The dead-man's switch could not help, because a switch that
#   alerts only on silence takes three nights *by design* here (see above) and by
#   then the failure looked like weather.
#
#   So the guard reports the one failure the switch is worst at. It reads the ping
#   URL out of `.env`, which is the point of the shape: `.env` is untracked, so it
#   survives every branch switch, rebase and checkout that can take this file
#   away. `/fail` marks the check DOWN immediately, grace or no grace, so a wrong
#   branch is a mail that morning rather than a hole discovered later.
#
#   The real fix is that unattended jobs should not run out of a working tree at
#   all, and this repo has no answer for that yet — deploy/MONITORING.md records
#   it as an open hazard rather than pretending the guard closed it. What the
#   guard buys is that the hazard is now loud.
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_NAME=edge-analytics-pull
# shellcheck source=archive-lib.sh
source "$(dirname "${BASH_SOURCE[0]}")/archive-lib.sh"

LOCKFILE="${EDGE_ANALYTICS_LOCKFILE:-/tmp/wpbl-edge-analytics-pull.lock}"

# Before the lock, so that failing to take it can still be reported: a night this
# job never starts is precisely what the switch exists to notice.
load_env DRY_RUN EDGE_ANALYTICS_DEST EDGE_ANALYTICS_DAYS EDGE_ANALYTICS_REDO \
         EDGE_ANALYTICS_ZONE EDGE_ANALYTICS_TOKEN_FILE EDGE_ANALYTICS_HEALTHCHECK_URL \
         EDGE_ANALYTICS_FRESHNESS_SSH EDGE_ANALYTICS_FRESHNESS_URL \
         EDGE_ANALYTICS_FRESHNESS_DEPLOYED_BY
DRY_RUN="${DRY_RUN:-0}"

# Under the Vault's contract directory, which is what enrols the store off-site —
# see WHERE THE STORE LIVES above before changing this.
DEST="${EDGE_ANALYTICS_DEST:-${WPBL_DATA_ROOT:?set WPBL_DATA_ROOT in .env}/wpbl-only/wpbl-edge}"
DAYS="${EDGE_ANALYTICS_DAYS:-7}"
REDO="${EDGE_ANALYTICS_REDO:-0}"
ZONE="${EDGE_ANALYTICS_ZONE:-82db33ccc719a5413dbb5be2c4f8e86f}"
TOKEN_FILE="${EDGE_ANALYTICS_TOKEN_FILE:-$HOME/.config/wpbl/cf-analytics.token}"

# Which switch this job reports to. Each unattended job has its own, so "the edge
# pull stopped" and "the Archive pull stopped" are different alerts.
HEARTBEAT_URL="${EDGE_ANALYTICS_HEALTHCHECK_URL:-}"
HEARTBEAT_URL_NAME=EDGE_ANALYTICS_HEALTHCHECK_URL

GRAPHQL_URL="${EDGE_ANALYTICS_GRAPHQL_URL:-https://api.cloudflare.com/client/v4/graphql}"

# Series (iii). The same host access-log-pull.sh uses, as the same unprivileged
# user: `deploy` on wpbl-stats-1, which is not the box's unsuffixed Tailscale name
# for the reason that file gives. The URL is the droplet's own loopback, reached
# from the far side of the SSH session and from nowhere else.
FRESHNESS_SSH="${EDGE_ANALYTICS_FRESHNESS_SSH:-deploy@wpbl-stats-1}"
FRESHNESS_URL="${EDGE_ANALYTICS_FRESHNESS_URL:-http://127.0.0.1:8081/internal/page-freshness}"

# When a 404 stops being "not deployed yet" and starts being a fault. See the
# header: the grace exists so a branch-side change does not page anyone, and the
# date exists so the grace cannot become permanent.
FRESHNESS_DEPLOYED_BY="${EDGE_ANALYTICS_FRESHNESS_DEPLOYED_BY:-2026-09-19}"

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

# --- The snapshot ------------------------------------------------------------
# The pre-deploy grace, in one place because two different symptoms reach it and
# they must expire on the same day. $1 says which one was seen. Exits 0 while the
# grace holds — the caller then reports a skip — and 1 once it has run out, having
# logged the difference itself.
not_deployed_yet() {
    if [ "$(date -u +%F)" \< "$FRESHNESS_DEPLOYED_BY" ]; then
        log "  freshness: $1 — #119's endpoint ships with the next deploy of main. Nothing written for tonight, and tonight is not recoverable later; this stops being tolerated on $FRESHNESS_DEPLOYED_BY."
        return 0
    fi
    log "ERROR: freshness: $1, and it is past $FRESHNESS_DEPLOYED_BY. Either the endpoint never deployed or the admin listener is not bound — deploy/docker-compose.prod.yml binds it as the web container's second ASPNETCORE_URLS. Every night since has been lost."
    return 1
}

# Tonight's `path -> tier`, off the droplet's admin listener. Returns 2 — not 1 —
# while the endpoint has yet to deploy, so the caller can tell "not shipped yet"
# from "the pull failed" without either of them being silent.
pull_freshness() {
    local raw="$TMPDIR_RUN/freshness.raw" err="$TMPDIR_RUN/freshness.err"
    local body="$TMPDIR_RUN/freshness.ndjson" code day n final status=0

    # BatchMode so a missing key fails now rather than waiting on a password
    # prompt no cron job will ever answer.
    ssh -o BatchMode=yes -o ConnectTimeout=15 "$FRESHNESS_SSH" \
        "curl -sS -m 60 -w '\n%{http_code}\n' '$FRESHNESS_URL'" > "$raw" 2>"$err" || status=$?

    # SSH hands back the remote command's exit status, except for its own failures,
    # which are 255. So 255 is "this laptop could not log in to the droplet" and
    # 7 is "it logged in and nothing was listening on that port" — two different
    # problems that would otherwise both read as "the pull failed".
    if [ "$status" = 255 ]; then
        log "ERROR: freshness: could not log in to $FRESHNESS_SSH — $(tr '\n' ' ' < "$err")"
        return 1
    fi

    # BOTH of these are the pre-deploy state, and the second is the one that will
    # actually happen: until the stack file below deploys, the web container binds
    # 8080 alone and curl gets a refused connection rather than a 404. A 404 is
    # what a *deployed* stack with an older image answers. Same treatment.
    if [ "$status" = 7 ]; then
        not_deployed_yet "nothing is listening on the admin listener at $FRESHNESS_URL" || return $?
        return 2
    fi
    [ "$status" = 0 ] \
        || { log "ERROR: freshness: the fetch failed with status $status — $(tr '\n' ' ' < "$err")"; return 1; }

    # The last line is curl's status; the line before it is the separator that
    # keeps the code off the end of the final row whether or not the body ended
    # with a newline of its own.
    code="$(tail -n 1 "$raw")"
    head -n -2 "$raw" > "$body"

    if [ "$code" = "404" ]; then
        not_deployed_yet "the origin answered 404 at $FRESHNESS_URL" || return $?
        return 2
    fi
    [ "$code" = "200" ] \
        || { log "ERROR: freshness: the origin answered $code, not 200"; return 1; }

    n=$(wc -l < "$body")
    # A site with no pages is not a possible answer, so an empty body is a broken
    # fetch — the same reasoning as the two series above.
    [ "$n" -gt 0 ] || { log "ERROR: freshness came back with no rows at all — that is not a quiet night, it is a broken fetch"; return 1; }

    jq -es 'all(.[]; (.date | type == "string") and (.path | startswith("/")) and (.tier | type == "string"))' \
        "$body" >/dev/null 2>&1 \
        || { log "ERROR: freshness: the response is not $n rows of {date, path, tier} — has the endpoint changed shape?"; return 1; }

    # The file is named from the rows, not from this machine's clock. They are one
    # snapshot taken at one instant, so more than one date in them is a bug rather
    # than a boundary to handle.
    day="$(jq -rs '[.[].date] | unique | if length == 1 then .[0] else "many" end' "$body")"
    [ "$day" != "many" ] \
        || { log "ERROR: freshness: the response carries more than one date — it is meant to be one instant"; return 1; }

    final="$DEST/freshness-$day.ndjson.gz"
    if [ "$REDO" != "1" ] && [ -f "$final" ]; then
        log "  freshness $day: already held, left alone (the first snapshot of a day is the one kept)"
        return 0
    fi

    # Stored verbatim: no sort, no projection. The site emits the rows in path
    # order and stamps each with its date, and reshaping them here would put a
    # second opinion about their format in a second place.
    gzip -9n < "$body" > "$final.part" || { rm -f "$final.part"; return 1; }
    mv -f "$final.part" "$final"
    log "  freshness $day: $n pages"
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

# Tonight's snapshot, after the walk rather than inside it: it is one measurement
# of now, not a day out of a window, and nothing about it is per-day catch-up.
if [ "$DRY_RUN" = "1" ]; then
    log "would fetch tonight's freshness snapshot: ssh $FRESHNESS_SSH -> $FRESHNESS_URL"
    log "done (dry run) — $fetched day(s) would be fetched, $skipped already held"
    exit 0
fi

freshness_status=0
pull_freshness || freshness_status=$?
# 2 is the endpoint not having deployed yet, which is a skip with a stated expiry
# (see the header). Anything else non-zero is a failure like any other.
[ "$freshness_status" = 0 ] || [ "$freshness_status" = 2 ] || failed=$((failed + 1))

# --- Did it actually arrive? ------------------------------------------------
# The store's own count, not this run's: a night with nothing to do is normal,
# and a night that quietly wrote nothing into an empty directory is not.
held_r=$(find "$DEST" -maxdepth 1 -name 'readership-*.ndjson.gz' | wc -l)
held_c=$(find "$DEST" -maxdepth 1 -name 'crawlers-*.ndjson.gz' | wc -l)
held_f=$(find "$DEST" -maxdepth 1 -name 'freshness-*.ndjson.gz' | wc -l)
log "store holds $held_r readership day(s), $held_c crawler day(s) and $held_f freshness snapshot(s), $(du -sh "$DEST" | cut -f1) on disk"

if [ "$failed" -gt 0 ]; then
    heartbeat /fail
    fail "$failed of this run's fetches failed — see the errors above. Days that succeeded are on disk; the next run retries the rest while they are still inside the 8-day window. A freshness snapshot is not among them — that night is simply gone (#119)."
fi

[ "$held_r" -gt 0 ] && [ "$held_c" -gt 0 ] \
    || { heartbeat /fail; fail "$DEST holds no files after a clean run — the destination or the query is wrong"; }

# No equivalent floor for freshness snapshots, deliberately: what would enforce it
# is FRESHNESS_DEPLOYED_BY above, which fails the run the first night the endpoint
# is still missing past its date. A second check here would only ever fire for a
# case that one already caught.

heartbeat
log "done — $fetched day(s) fetched, $skipped already held"
