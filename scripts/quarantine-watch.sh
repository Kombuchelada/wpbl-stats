#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# quarantine-watch: turn a new quarantine into a Claude Code session on Homelab
#
# WHY THIS EXISTS
#   A quarantined game is a game whose stat lines are being held back from every
#   season total and leaderboard, and roughly half of them turn out to be this
#   site's own parser defects rather than bad upstream data (issue #105). The
#   quarantine switch already says so within seconds — but into an inbox, which
#   is where the finding then sits until somebody sits down at the repo. This
#   closes that gap: the same event opens a session that has the repo, the local
#   Archive and `gh`, and is told to investigate, file what it finds, and push a
#   notification to the phone.
#
# NO AI IN THE POLLING PATH — DO NOT "SIMPLIFY" THAT AWAY
#   Everything in this file is deterministic shell run by a systemd user timer.
#   The alternative shape — a session that wakes up and decides for itself
#   whether anything happened — spends tokens on every quiet poll, all season,
#   and can talk itself into a finding on a day there is nothing to find. All
#   the judgement lives in the session this launches, and none of it here.
#
# WHY IT POLLS THE API RATHER THAN BEING PUSHED TO
#   The droplet pings outward only and Homelab is behind a home router, so there
#   is no inbound path that does not involve opening one. healthchecks.io is
#   already holding the durable record of every transition — including its body,
#   which names each game and its cause — so reading it back is the whole
#   integration. Latency is a few minutes and a quarantine is not an emergency
#   (deploy/MONITORING.md): the provider revises play-by-play for days and a
#   game often reconciles by itself within hours.
#
#   The read needs the read-**write** key: healthchecks.io's read-only keys can
#   list checks but cannot fetch a ping's logged body, and the body is the part
#   that names the games. HEALTHCHECKSIO_RW_API_KEY in Homelab's .env is the one
#   deploy/MONITORING.md already documents for auditing the checks.
#
# WHAT COUNTS AS NEW, AND WHY IT IS THE CURRENT SET RATHER THAN THE HISTORY
#   Each ping body states the *whole* set of games holding lines back, so this
#   reads the latest ping, diffs the set against the last one it saw, and acts
#   only on games that have appeared. Consequences worth stating out loud:
#
#     - A game that stays quarantined across polls is investigated once, not
#       every five minutes.
#     - A game that reconciled and then fell out again **is** investigated
#       again. That is a different finding from the first one, and often a more
#       interesting one, so the dedupe is scoped to one spell of quarantine
#       rather than to the game for ever.
#     - A game that quarantined *and recovered* while this machine was asleep is
#       never investigated. That is deliberate: self-healing is the normal case
#       here, and an investigation into a condition that no longer exists is the
#       kind of noise deploy/MONITORING.md refuses everywhere else. The condition
#       is what gets investigated, not the history.
#     - The first run records what it finds and launches nothing. Without that,
#       installing the timer on a day two games are quarantined would open two
#       sessions about conditions that are already known, and a droplet rebuild
#       replaying the whole Archive could open a dozen.
#
#   The re-arm is the case that would otherwise turn one event into two sessions.
#   When a game joins a set that already had one in it, the switch pings green
#   and then immediately red again, so a poll landing in that gap sees an empty
#   set. Taken at face value it would drop every known game and re-launch them
#   all seconds later. The green half says so in its body, and this skips it.
#
# USAGE
#   ./scripts/quarantine-watch.sh              # one poll; what the timer runs
#   ./scripts/quarantine-watch.sh install      # install and start the user timer
#   ./scripts/quarantine-watch.sh remove       # stop and delete it
#   ./scripts/quarantine-watch.sh status       # timer, state file, live sessions
#
#   DRY_RUN=1 ./scripts/quarantine-watch.sh    # poll and report, launch nothing
#
# SETTINGS — from .env or the environment, the environment winning
#   HEALTHCHECKSIO_RW_API_KEY   required, from Homelab's .env
#   QUARANTINE_WATCH_CHECK      check name, default "wpbl quarantine"
#   QUARANTINE_WATCH_API_BASE   default https://healthchecks.io/api/v3
#   QUARANTINE_WATCH_STATE      default ~/.local/state/wpbl-stats/quarantine-watch.json
#   QUARANTINE_WATCH_LOG_DIR    where each session's transcript is piped
#   QUARANTINE_WATCH_MAX        games before one session covers them all, default 3
#   QUARANTINE_WATCH_CLAUDE     the binary, default `claude`
#   QUARANTINE_WATCH_CLAUDE_ARGS  default --remote-control (see below); this is
#                               where a permission allowlist flag would go
#   QUARANTINE_WATCH_LAUNCH     replaces the launcher entirely; run with the
#                               session name as $1 and the prompt as $2
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_NAME=quarantine-watch
# shellcheck source=archive-lib.sh
source "$(dirname "${BASH_SOURCE[0]}")/archive-lib.sh"

UNIT_DIR="${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user"
UNIT_NAME=wpbl-quarantine-watch

# Read *after* .env, not before it. Resolving these at source time would make
# every setting below environment-only and silently ignore the same name in
# .env, which is where every other setting this repo has lives — and the failure
# would be a poller quietly watching the default check under the default state
# file rather than the configured ones. Naming them to load_env keeps the other
# precedence intact: an inline `QUARANTINE_WATCH_MAX=1 ./quarantine-watch.sh`
# still beats the file.
settings() {
    load_env DRY_RUN QUARANTINE_WATCH_CHECK QUARANTINE_WATCH_API_BASE \
        QUARANTINE_WATCH_STATE QUARANTINE_WATCH_LOG_DIR QUARANTINE_WATCH_MAX \
        QUARANTINE_WATCH_CLAUDE QUARANTINE_WATCH_CLAUDE_ARGS QUARANTINE_WATCH_LAUNCH

    CHECK_NAME="${QUARANTINE_WATCH_CHECK:-wpbl quarantine}"
    API_BASE="${QUARANTINE_WATCH_API_BASE:-https://healthchecks.io/api/v3}"
    STATE_FILE="${QUARANTINE_WATCH_STATE:-${XDG_STATE_HOME:-$HOME/.local/state}/wpbl-stats/quarantine-watch.json}"
    LOG_DIR="${QUARANTINE_WATCH_LOG_DIR:-${XDG_STATE_HOME:-$HOME/.local/state}/wpbl-stats/quarantine-sessions}"
    MAX_SESSIONS="${QUARANTINE_WATCH_MAX:-3}"

    # `--remote-control` is not a nicety, it is the reason the session is
    # interactive at all. Plain `claude -p` does not support Remote Control, and
    # the PushNotification tool only reaches the phone over a live Remote Control
    # connection — a headless session would notify Homelab's desktop, where
    # nobody is sitting, and the whole feature would look like it worked.
    # Interactive also leaves the session alive to be steered from the phone when
    # the notification is tapped, which is what issue #105 asked for.
    CLAUDE_BIN="${QUARANTINE_WATCH_CLAUDE:-claude}"
    CLAUDE_ARGS="${QUARANTINE_WATCH_CLAUDE_ARGS:---remote-control}"
}

api() {
    curl -fsS -m 30 --retry 2 -H "X-Api-Key: $HEALTHCHECKSIO_RW_API_KEY" "$API_BASE/$1"
}

# Single-quotes a string for a shell that will be handed it as one word — tmux
# joins its command arguments back into a string and runs the result with /bin/sh,
# so the prompt has to survive one more round of parsing than it looks like.
shquote() { printf "'%s'" "${1//\'/\'\\\'\'}"; }

# ---------------------------------------------------------------------------
# Reading the switch
# ---------------------------------------------------------------------------

# The check's uuid, by name. Failing here is the point: a renamed check, or a key
# scoped to the wrong project, otherwise looks exactly like a season in which
# nothing ever goes wrong — and this is the one check on the account whose
# silence is normal, so nothing else would ever notice.
check_uuid() {
    local checks uuid
    checks=$(api "checks/") || fail "could not reach the healthchecks.io API at $API_BASE"
    uuid=$(jq -r --arg name "$CHECK_NAME" \
        'first(.checks[] | select(.name == $name) | .uuid) // empty' <<<"$checks")
    [ -n "$uuid" ] || fail "no check named '$CHECK_NAME' — is HEALTHCHECKSIO_RW_API_KEY the right project's key?"
    printf '%s' "$uuid"
}

# Parses a /fail body into `<game id> <tab> <cause>` lines. The body's format is
# QuarantineSwitch.Body's, one game per line:
#   <provider id> — <cause> https://wpblstats.com/games/<provider id>
parse_body() {
    local line id rest cause
    while IFS= read -r line; do
        case "$line" in *" — "*) ;; *) continue ;; esac
        id="${line%% — *}"
        rest="${line#* — }"
        cause="${rest% https://*}"
        printf '%s\t%s\n' "$id" "$cause"
    done
}

# ---------------------------------------------------------------------------
# Launching
# ---------------------------------------------------------------------------

prompt_for() {
    local subject="$1" findings="$2"
    cat <<PROMPT
$subject on wpblstats.com, so its stat lines are being held back from every season total and leaderboard.

This site's own classification of the cause:

$findings

Investigate, starting from that classification rather than from scratch: QuarantineCauses.Explain in src/WpblStats.Core/Curation/QuarantineCauses.cs is what produced it, and it is what /quarantine renders. Roughly half of all causes turn out to be this site's own parser defects rather than bad upstream data, so establish which this is, using the game's snapshots in the local archive under ./archive and on the site itself. Background: deploy/MONITORING.md, section "The quarantine switch is inside the thing it watches, on purpose".

Then do both of these, in this order:
1. File a GitHub issue in Kombuchelada/wpbl-stats with what you found — the game, the cause, whether it is ours or the provider's, and what a fix would touch. See docs/agents/issue-tracker.md for the conventions. If it is a new quirk of the upstream feed, record it in docs/api-recon.md in the same pass.
2. Send a push notification with the one-line verdict and the issue link.

You were started unattended by scripts/quarantine-watch.sh; nobody is watching the terminal. Do not change code, deploy, or close anything without being asked — investigate, write it up, and wait.
PROMPT
}

# Games this poll meant to investigate and could not, so that they are left out
# of the recorded state and count as new again next time. Without it the `|| log`
# below swallows the failure, the game is written down as known, and it is never
# looked at by anything.
FAILED=""

# Starts one session and, if it could not be started, remembers the games it
# would have covered. $3 onwards are those game ids.
investigate() {
    local session="$1" prompt="$2"
    shift 2

    if launch "$session" "$prompt"; then
        return 0
    fi

    log "WARNING: could not start $session — $* stay(s) new and the next poll tries again"
    FAILED+="$(printf '%s\n' "$@")"$'\n'
}

# The contract QUARANTINE_WATCH_LAUNCH overrides: session name, then prompt.
launch() {
    local session="$1" prompt="$2"

    if [ "${DRY_RUN:-0}" = "1" ]; then
        log "DRY_RUN: would launch session $session"
        return 0
    fi

    if [ -n "${QUARANTINE_WATCH_LAUNCH:-}" ]; then
        bash -c "$QUARANTINE_WATCH_LAUNCH" "$SCRIPT_NAME" "$session" "$prompt"
        return
    fi

    # An investigation already open for this game is the answer to "has this been
    # looked at" — a second session would race the first one to file the issue.
    if tmux has-session -t "=$session" 2>/dev/null; then
        log "a session named $session is already open — leaving it alone"
        return 0
    fi

    mkdir -p "$LOG_DIR"
    tmux new-session -d -s "$session" -c "$REPO_ROOT" \
        "$CLAUDE_BIN $CLAUDE_ARGS $(shquote "$prompt")" \
        || return 1
    # Interactive means there is no stdout to redirect, so the transcript is
    # taken off the pane instead. Without it the entire run is invisible to
    # anyone who was not watching when it happened.
    tmux pipe-pane -o -t "$session" "cat >> $(shquote "$LOG_DIR/$session.log")" 2>/dev/null || true
    log "launched $session (tmux attach -t $session)"
}

# ---------------------------------------------------------------------------
# One poll
# ---------------------------------------------------------------------------

poll() {
    settings
    [ -n "${HEALTHCHECKSIO_RW_API_KEY:-}" ] \
        || fail "HEALTHCHECKSIO_RW_API_KEY is unset in $ENV_FILE — the read-only key cannot fetch ping bodies, which is where the game ids are"

    local uuid pings latest type n body
    uuid=$(check_uuid)

    pings=$(api "checks/$uuid/pings/") || fail "could not read the pings of check '$CHECK_NAME'"
    # /start and /log pings would be neither a state nor a transition; the switch
    # sends none today, and a future one must not be read as "nothing is wrong".
    latest=$(jq -r 'first(.pings[] | select(.type == "success" or .type == "fail") | "\(.type) \(.n)") // empty' <<<"$pings")

    if [ -z "$latest" ]; then
        # Weeks of nothing is this check's normal state, so this is not an error.
        log "the switch has never been pinged — nothing has been quarantined since it was wired"
        [ -f "$STATE_FILE" ] || write_state ""
        return 0
    fi

    type="${latest%% *}"
    n="${latest##* }"
    # Not `|| true`. A body this run could not fetch would otherwise read as "no
    # games are quarantined", which overwrites the state with an empty set — and
    # the next poll that *does* fetch it then treats every game in it as new and
    # investigates the lot again. A transient API failure must fail the poll.
    body=$(api "checks/$uuid/pings/$n/body") \
        || fail "could not read the body of ping $n — it is where the game ids are"

    local quarantined=""
    if [ "$type" = "fail" ]; then
        quarantined=$(parse_body <<<"$body")
    elif [[ "$body" == Clearing\ to\ report\ a\ new\ quarantine* ]]; then
        # The green half of a re-arm. Nothing was resolved and the red that names
        # the games is milliseconds behind it; the next poll will see it.
        log "a re-arm is in progress — waiting for the /fail that follows it"
        return 0
    fi

    local count
    count=$(printf '%s' "$quarantined" | grep -c . || true)

    if [ ! -f "$STATE_FILE" ]; then
        write_state "$quarantined"
        log "first run — recorded $count quarantined game(s) without investigating them; from here on only new ones are"
        return 0
    fi

    local known new
    known=$(jq -r '.games[]?' "$STATE_FILE")
    # `printf '%s\n'` rather than `printf '%s'`: without the trailing newline the
    # last line of the list is read and then dropped, because `read` reports
    # end-of-input for it and the loop body never runs. With one game
    # quarantined that is every game.
    new=$(printf '%s\n' "$quarantined" | while IFS=$'\t' read -r id cause; do
        [ -n "$id" ] || continue
        grep -Fxq -- "$id" <<<"$known" || printf '%s\t%s\n' "$id" "$cause"
    done)

    if [ -z "$new" ]; then
        write_state "$quarantined"
        log "nothing new ($count quarantined)"
        return 0
    fi

    local new_count
    new_count=$(printf '%s\n' "$new" | grep -c .)
    log "$new_count newly quarantined game(s) of $count"

    if [ "$new_count" -gt "$MAX_SESSIONS" ]; then
        # A parser regression can take the whole slate at once. One session each
        # would then be a dozen Claude Code sessions on one laptop investigating
        # the same defect, and the one thing none of them would see is that they
        # have it in common.
        investigate "quarantine-many-$(date +%Y%m%d-%H%M%S)" \
            "$(prompt_for "$new_count games have just entered quarantine together" \
                "$(printf '%s\n' "$new" | sed 's/\t/ — /;s/^/  /')")" \
            $(printf '%s\n' "$new" | cut -f1)
    else
        while IFS=$'\t' read -r id cause; do
            [ -n "$id" ] || continue
            investigate "quarantine-$id" \
                "$(prompt_for "Game $id has just entered quarantine" "  $id — $cause")" \
                "$id"
        done <<<"$new"
    fi

    # A game whose session could not be started is left out of what gets written
    # down, so it is still new next poll. Recording it would be the worst of both
    # worlds: nothing investigated it, and nothing ever will.
    if [ -n "$FAILED" ]; then
        quarantined=$(printf '%s\n' "$quarantined" | while IFS=$'\t' read -r id cause; do
            [ -n "$id" ] || continue
            grep -Fxq -- "$id" <<<"$FAILED" || printf '%s\t%s\n' "$id" "$cause"
        done)
    fi

    write_state "$quarantined"
}

# The set this poll acted on, as the next poll's baseline. Causes are kept for
# whoever reads the file by hand — the diff is on ids alone.
write_state() {
    [ "${DRY_RUN:-0}" != "1" ] || return 0
    mkdir -p "$(dirname "$STATE_FILE")"
    printf '%s' "${1:-}" | jq -R -s --arg at "$(date -Iseconds)" '
        {
            at: $at,
            games: [splits("\n") | select(length > 0) | split("\t")[0]],
            causes: [splits("\n") | select(length > 0) | split("\t") | {game: .[0], cause: (.[1] // "")}]
        }' >"$STATE_FILE.part"
    mv "$STATE_FILE.part" "$STATE_FILE"
}

# ---------------------------------------------------------------------------
# The timer
# ---------------------------------------------------------------------------

install_timer() {
    settings
    command -v systemctl >/dev/null || fail "no systemctl here"
    mkdir -p "$UNIT_DIR"
    local unit
    for unit in "$UNIT_NAME.service" "$UNIT_NAME.timer"; do
        sed "s|@REPO@|$REPO_ROOT|g" "$REPO_ROOT/deploy/systemd/$unit" >"$UNIT_DIR/$unit"
        log "wrote $UNIT_DIR/$unit"
    done
    systemctl --user daemon-reload
    systemctl --user enable --now "$UNIT_NAME.timer"
    log "timer enabled; next run: $(systemctl --user list-timers --no-legend "$UNIT_NAME.timer" | head -1)"
    # Deliberately not `loginctl enable-linger`: the session this launches uses
    # your Claude Code credentials and your tmux, and your home is an encrypted
    # mount that only exists while you are logged in. A poll while logged out
    # would have nothing to launch into. Missing a window costs nothing — the
    # switch's record is durable, and the first poll after login reads the
    # current set and catches up.
}

remove_timer() {
    systemctl --user disable --now "$UNIT_NAME.timer" 2>/dev/null || true
    rm -f "$UNIT_DIR/$UNIT_NAME.timer" "$UNIT_DIR/$UNIT_NAME.service"
    systemctl --user daemon-reload
    log "removed"
}

status() {
    settings
    systemctl --user list-timers --all "$UNIT_NAME.timer" || true
    echo
    if [ -f "$STATE_FILE" ]; then
        echo "state ($STATE_FILE):"
        cat "$STATE_FILE"
    else
        echo "no state file at $STATE_FILE — the next poll will be a first run"
    fi
    echo
    echo "open investigations:"
    tmux list-sessions -F '  #{session_name}' 2>/dev/null | grep quarantine- || echo "  none"
}

case "${1:-poll}" in
    poll) poll ;;
    install) install_timer ;;
    remove) remove_timer ;;
    status) status ;;
    *) fail "unknown command '$1' — poll, install, remove or status" ;;
esac
