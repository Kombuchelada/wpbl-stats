#!/usr/bin/env bash
# Shared plumbing for the scripts that move bytes between a machine and the
# bucket: scripts/archive-migrate.sh (once, up), scripts/archive-pull.sh
# (nightly, down, on Homelab) and scripts/pg-backup.sh (nightly, up, on the
# droplet). Sourced, never executed.
#
# The first two talk to the same bucket with different keys and in different
# directions, and both must agree on one thing: what an Archive object is. That
# definition lives here, once, as ARCHIVE_FILTERS.
#
# What the three genuinely share is the shape of an unattended job: read
# credentials from one file, name the key you are entitled to, and report to a
# dead-man's switch so that silence is the alert.

# Where the repo is, from wherever the caller was invoked (cron gives no cwd
# worth trusting).
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

log()  { printf '%s [%s] %s\n' "$(date '+%Y-%m-%d %H:%M:%S')" "${SCRIPT_NAME:-archive}" "$*"; }
fail() { printf '%s [%s] ERROR: %s\n' "$(date '+%Y-%m-%d %H:%M:%S')" "${SCRIPT_NAME:-archive}" "$*" >&2; exit 1; }

# The Archive's layout is an interface (ADR-0003): `rest/games/<stamp>-<offset>.json`
# (one object per page of a poll since 2026-09-03, `<stamp>.json` before it),
# `rest/boxscore/<game>/<stamp>.json`, `rest/standings/<season>/<stamp>.json`,
# `ws/<game>/<date>.jsonl`, and `wp/<collection>/<stamp>-p<page>.json` — the
# league's own records, a second provider on a second host. Anything else
# in the directory — capture.py's log, its lock file, the .NET sync's ledger,
# a half-written `.part` — is a machine's bookkeeping about the Archive, not a
# part of it, and the bucket is the wrong home for it. This mirrors the rule
# .NET capture's WorkingCopy.EnumerateObjects applies to the same directory, so
# a migrated archive and a synced one hold the same set of keys.
#
# `wp/` was missing here until 2026-08-09, which is worth remembering rather than
# quietly fixing: the sync up is C# and admits everything the working copy holds,
# so those objects reached the bucket while the pull down excluded them — and
# because the pull verifies its own work by counting through these same filters,
# the arithmetic agreed with itself every night. A tree can go missing from the
# second copy without a single failed run. Any tree capture writes belongs here
# the day it is added.
#
# Order matters — rclone takes the first matching rule — and that is exactly why
# these are --filter rules rather than a mix of --include and --exclude: rclone
# parses those two in an indeterminate order and says so, loudly, on every run.
# A pattern with no leading `/` matches a basename at any depth, so `- .*` covers
# a dotfile anywhere; the anchored `+` rules admit the Archive's three trees, and
# the closing `- *` drops everything else.
ARCHIVE_FILTERS=(
    --filter "- .*"
    --filter "- *.part"
    --filter "+ /rest/**"
    --filter "+ /ws/**"
    --filter "+ /wp/**"
    --filter "- *"
)

# rclone flags both directions want. Not --stats-one-line: it drops the Checks:
# count, and on a night with nothing new that count is the entire signal that
# the job did anything at all.
ARCHIVE_RCLONE_ARGS=(
    --stats 5m
    --fast-list
    --transfers 8
    --retries 3
    -v
)

# Which file holds this machine's secrets. On Homelab it is the repo's .env,
# written by scripts/tf-sync.sh; on the droplet the repo checkout holds nothing
# secret at all and the env file is root-owned under /etc/wpbl, so the caller
# says which one it means. Either way there is exactly one, and no rclone.conf
# anywhere, so there is no second copy of these credentials to rotate, back up,
# or leak.
ENV_FILE="${WPBL_ENV_FILE:-$REPO_ROOT/.env}"

# Reads that file into the environment.
# Any names passed are settings the caller may override from the command line:
# `set -a; source .env` exports over the top of the environment, so without this
# `DRY_RUN=1 ./archive-pull.sh` would be silently turned back into a real run by
# a file that happens to mention DRY_RUN — and `ARCHIVE_PULL_DEST=/tmp/x` would
# quietly write to the configured location instead.
load_env() {
    local var kv
    local overrides=()
    for var in "$@"; do
        [ -n "${!var+set}" ] && overrides+=("$var=${!var}")
    done

    [ -f "$ENV_FILE" ] || fail "no env file at $ENV_FILE — on Homelab, run scripts/tf-sync.sh after an apply; on the droplet, see deploy/README.md"
    set -a
    # shellcheck source=/dev/null
    source "$ENV_FILE"
    set +a

    for kv in ${overrides[@]+"${overrides[@]}"}; do
        export "${kv?}"
    done
}

# Conjures the remote `spaces:` from a named pair of credentials, so each script
# names the key it is entitled to: `use_spaces_key CAPTURE` for the read-write
# migration, `use_spaces_key HOMELAB` for the read-only pull.
use_spaces_key() {
    local role="$1"
    local id_var="${role}_SPACES_ACCESS_KEY_ID" secret_var="${role}_SPACES_SECRET_KEY"

    for var in ARCHIVE_BUCKET ARCHIVE_ENDPOINT "$id_var" "$secret_var"; do
        [ -n "${!var:-}" ] || fail "$var is unset or empty in $ENV_FILE"
    done

    export RCLONE_CONFIG_SPACES_TYPE=s3
    export RCLONE_CONFIG_SPACES_PROVIDER=DigitalOcean
    export RCLONE_CONFIG_SPACES_ENDPOINT="${ARCHIVE_ENDPOINT#https://}"
    export RCLONE_CONFIG_SPACES_ACCESS_KEY_ID="${!id_var}"
    export RCLONE_CONFIG_SPACES_SECRET_ACCESS_KEY="${!secret_var}"
    # Before its first upload rclone issues CreateBucket to be sure the target
    # exists. Every key here is scoped to this one bucket, so that call 403s and
    # takes the whole transfer down with it. The bucket is Terraform's and its
    # existence is not in question. (It bites only on a run with something to
    # upload, so a clean no-op run hides it — see the sibling repo's
    # backup-archive.sh, which learned this the expensive way.)
    export RCLONE_CONFIG_SPACES_NO_CHECK_BUCKET=true
}

# How many objects a location holds, by rclone's own count. Parsing failures
# yield an empty string rather than killing the caller under `set -e`: this is
# reporting, and a run that transferred and verified everything must not be
# recorded as a failure because a summary line could not be read.
object_count() {
    rclone size "$@" --json 2>/dev/null | grep -o '"count":[0-9]*' | cut -d: -f2 || true
}

# Checks that every object under $1 is present at $2 and matches by checksum,
# and says what is missing when it is not. One-way in both directions of travel:
# the claim being made is never that the two sides are identical — the bucket
# holds more than Homelab the moment the droplet's capture writes to it, and a
# `copy` that never deletes leaves Homelab holding more than the bucket.
#
# $3 is a scratch file the caller owns; its contents are rclone's report.
#
# $4, when given, is a cutoff timestamp (RFC3339, e.g. 2026-08-05T11:30:00Z):
# only objects modified before it are checked. A caller copying from a bucket
# that is still being written to needs this, because "everything that is in the
# bucket" is not a set that holds still long enough to be verified — see
# archive-pull.sh, which learned it the hard way. Callers verifying a source
# that cannot change (archive-migrate.sh's frozen copy) pass nothing.
#
# rclone stamps a downloaded file with the source object's own modtime, so the
# cutoff partitions both sides identically and nothing lands in scope on one
# side but not the other. Absolute times need the trailing Z to be read as UTC;
# without it rclone reads them in the box's local zone, which on Homelab is
# seven hours of silently wrong scope.
#
# rclone resolves an absolute cutoff into a fixed instant once, when it builds
# the filter, so it does not slide while the command runs — the scope of a
# single invocation is stable. What is not stable is the scope *between*
# invocations: an Archive object is not immutable, because a frame log is
# re-uploaded whole on every append, and each re-upload carries that object out
# of an older cutoff. Two commands sharing one cutoff therefore see two
# different sets if minutes pass between them; archive-pull.sh's coverage guard
# is where that bites and where the arithmetic is worked out.
verify_holds() {
    local src="$1" dest="$2" out="$3" cutoff="${4:-}"
    local age=()
    [ -z "$cutoff" ] || age=(--min-age "$cutoff")
    if rclone check "$src" "$dest" --one-way --checksum \
            "${ARCHIVE_FILTERS[@]}" ${age[@]+"${age[@]}"} --fast-list >"$out" 2>&1; then
        return 0
    fi
    log "verification found differences:"
    grep -E '(ERROR|NOTICE)' "$out" | head -50 >&2 || true
    return 1
}

# The healthchecks.io *management* API, which is a different thing from pinging:
# it is authenticated with the read-write key and it is how the two quarantine
# scripts read the switch (quarantine-watch.sh) and stand one up
# (quarantine-stall-alert.sh). One home for the base URL, the header and the
# timeouts, because a script that quietly talked to a different account, or gave
# up after a shorter wait, would look exactly like a season with nothing wrong.
#
# $1 is the path under the base; anything after it is passed to curl, which is
# how a caller POSTs. Resolved per call rather than at source time: settings are
# read after .env (see quarantine-watch.sh's `settings`), and a value fixed here
# would be fixed before the file that configures it had been read.
hc_api_base() { printf '%s' "${QUARANTINE_WATCH_API_BASE:-https://healthchecks.io/api/v3}"; }

hc_api() {
    local path="$1"
    shift
    curl -fsS -m 30 --retry 2 -H "X-Api-Key: $HEALTHCHECKSIO_RW_API_KEY" \
        ${@+"$@"} "$(hc_api_base)/$path"
}

# Pings a dead-man's switch, if one is configured. Never fatal: an unreachable
# healthchecks.io must not turn a good pull into a failed one — the switch's own
# alert covers the case where the ping genuinely never lands.
#
# $1 is the suffix, and is omitted for the success ping — hence `${1:-}` rather
# than `$1`, which `set -u` turns into a failure at the exact moment the script
# is reporting that it succeeded.
#
# $2 is an optional body, POSTed and kept by healthchecks.io as the ping's log,
# which is what the notification quotes. Only worth sending when the job has
# something to say beyond "it ran" — reconciliation-check.sh names the games it
# found. Omitting it sends the same bare GET the other two switches always have.
heartbeat() {
    local url="${HEARTBEAT_URL:-}"
    if [ -z "$url" ]; then
        # Said out loud, every run, because the failure this covers is silence:
        # a log full of clean runs is exactly what an unwatched job also looks
        # like the night it stops running.
        [ -n "${HEARTBEAT_ABSENCE_LOGGED:-}" ] || log "no dead-man's switch configured (${HEARTBEAT_URL_NAME:-HEARTBEAT_URL} is unset) — nothing is watching this job"
        HEARTBEAT_ABSENCE_LOGGED=1
        return 0
    fi
    # A dry run must not touch the switch: it reports a start it will never
    # finish, which reads as "the nightly pull is overdue" to whoever is paged.
    [ "${DRY_RUN:-0}" != "1" ] || return 0
    # Built as an empty array and only then filled: `("${2:+--data-raw}")` looks
    # equivalent and is not — with no body it yields a one-element array holding
    # an empty string, which curl reads as a second, empty URL and rejects,
    # taking the two switches that never pass a body down with it.
    local body=()
    [ -z "${2:-}" ] || body=(--data-raw "$2")
    curl -fsS -m 10 --retry 3 -o /dev/null ${body[@]+"${body[@]}"} "${url%/}${1:-}" \
        || log "WARNING: dead-man's-switch ping '${1:-success}' did not land"
}
