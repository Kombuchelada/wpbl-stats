#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# quarantine-stall-alert: the investigation session's cry for help
#
# WHY THIS EXISTS
#   scripts/quarantine-watch.sh launches a Claude Code session with nobody at
#   the keyboard. If that session asks for permission to do something its
#   allowlist does not cover, it stops and waits — and a session waiting for a
#   human looks exactly like a session thinking: the tmux session is alive, the
#   transcript stops mid-sentence, and no notification ever arrives. The feature
#   fails completely while every part of it anyone watches stays green (#133).
#
#   Claude Code fires its `Notification` hook the moment that happens, so this
#   is wired to that event in deploy/claude/quarantine-investigation.settings.json
#   and turns it into the one thing this project already knows how to be woken
#   by: a healthchecks.io switch going red (deploy/MONITORING.md).
#
# WHAT IT IS NOT
#   Not a timeout, and not a watchdog. It reports the one stall Claude Code can
#   name for itself — waiting on input from a human who is not there. A session
#   that wedges without asking for anything is still invisible to it, and the
#   allowlist is what keeps that population small.
#
# WHY IT CREATES ITS OWN CHECK
#   The alert has to exist before the first stall, and a manual dashboard step
#   before an unattended feature works is a step that gets skipped — the failure
#   then being silence, which is the exact failure this file is here to prevent.
#   POST /checks/ with `unique: ["name"]` is an upsert, so every run converges on
#   one check and the first stall stands its own alerting up. `channels: "*"`
#   matters: a check created through the API with no channels named is assigned
#   to no integrations at all, and would go red where nobody is looking.
#
# WHY IT PINGS GREEN BEFORE IT PINGS RED
#   healthchecks.io notifies on a change of *status*, not on a ping, so a second
#   stall while the check is already down would mail nobody — the same trap the
#   quarantine switch itself hit, and the same answer: re-arm. The green ping
#   says in its body that nothing was resolved, so the pair reads as one event
#   rather than as a switch that flapped.
#
# USAGE
#   Claude Code runs it with the hook payload on stdin. To exercise it by hand:
#
#     printf '%s' '{"notification_type":"permission_prompt",
#                   "notification_message":"Claude needs your permission to use Bash"}' \
#       | ./scripts/quarantine-stall-alert.sh
#
# SETTINGS — from .env or the environment, the environment winning
#   It reads .env for itself rather than inheriting anything from the poll that
#   started the session, and that is not belt and braces: tmux hands a new
#   session the *server's* environment, not the client's, so a variable exported
#   by scripts/quarantine-watch.sh reaches nothing inside the session it opens.
#
#   HEALTHCHECKSIO_RW_API_KEY     required, from Homelab's .env; the same key
#                                 scripts/quarantine-watch.sh reads the switch with
#   QUARANTINE_WATCH_API_BASE     default https://healthchecks.io/api/v3
#   QUARANTINE_WATCH_STALL_CHECK  check name, default "wpbl quarantine session"
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_NAME=quarantine-stall-alert
# shellcheck source=archive-lib.sh
source "$(dirname "${BASH_SOURCE[0]}")/archive-lib.sh"

# A hook's exit code and output are discarded by Claude Code, so nothing here
# can report a problem to the session it is running inside. What it says goes to
# this process's stdout and stderr, which tmux pipe-pane captures into the
# session transcript alongside the stall it failed to report — the only record
# there is that it tried.

load_env QUARANTINE_WATCH_API_BASE QUARANTINE_WATCH_STALL_CHECK

CHECK_NAME="${QUARANTINE_WATCH_STALL_CHECK:-wpbl quarantine session}"

[ -n "${HEALTHCHECKSIO_RW_API_KEY:-}" ] \
    || fail "HEALTHCHECKSIO_RW_API_KEY is unset in $ENV_FILE — there is no way to raise the alarm"

# The hook payload, or nothing if this was run by hand with no stdin. Read
# without failing the script: a malformed payload must still produce an alert,
# because *that a human is needed at all* is the whole message and the details
# are decoration.
payload=""
if [ ! -t 0 ]; then
    payload=$(timeout 5 cat || true)
fi

# The first of the named keys the payload actually has. Two names for the same
# thing is not defensiveness: Claude Code 2.1.233 sends `message` where the hooks
# reference documents `notification_message`, so a reader that trusted either one
# alone would send an alert with the useful half missing.
field() {
    printf '%s' "$payload" | jq -r --args '
        first(.[0][$ARGS.positional[]] | select(. != null and . != "")) // empty
    ' -s -- "$@" 2>/dev/null || true
}

type=$(field notification_type)
message=$(field notification_message message)
title=$(field notification_title title)
transcript=$(field transcript_path)

# The session name is the handle the human actually uses — `tmux attach -t` it,
# or tap it on the phone — and it is not in the payload. tmux puts TMUX_PANE in
# the environment of everything it starts, so the pane knows which session it is.
session=""
if [ -n "${TMUX_PANE:-}" ] && command -v tmux >/dev/null 2>&1; then
    session=$(tmux display-message -p -t "$TMUX_PANE" '#{session_name}' 2>/dev/null || true)
fi
if [ -n "$session" ]; then
    session_line="$session (tmux attach -t $session)"
else
    session_line="unknown — no tmux session name in this process's environment"
fi

# ---------------------------------------------------------------------------
# The check
# ---------------------------------------------------------------------------

# The switch's ping URL, creating the check the first time anything stalls — an
# upsert, so every run converges on one check rather than leaving a trail of
# them. The long timeout is the point: this switch must never go red on its own
# schedule, only when something has been pinged into it. A dead-man's switch it
# is not — the session it watches is supposed to be silent for weeks at a time.
check_ping_url() {
    local response
    response=$(hc_api "checks/" \
        -H "Content-Type: application/json" \
        -X POST \
        --data-binary @- <<JSON
{
  "name": $(printf '%s' "$CHECK_NAME" | jq -R .),
  "unique": ["name"],
  "timeout": 31536000,
  "grace": 3600,
  "channels": "*",
  "desc": "A quarantine investigation on Homelab needs a human: a session is waiting on a prompt nobody is there to answer, or one could not be started at all. Raised by scripts/quarantine-stall-alert.sh; see deploy/MONITORING.md."
}
JSON
    ) || return 1
    printf '%s' "$response" | jq -r '.ping_url // empty'
}

HEARTBEAT_URL=$(check_ping_url) \
    || fail "could not create or find the check '$CHECK_NAME' — is HEALTHCHECKSIO_RW_API_KEY the right project's key?"
[ -n "$HEARTBEAT_URL" ] \
    || fail "the API returned no ping_url for '$CHECK_NAME'"
export HEARTBEAT_URL

# ---------------------------------------------------------------------------
# The alert
# ---------------------------------------------------------------------------

# The same switch covers a session that stopped and a session that never
# started — scripts/quarantine-watch.sh pipes in a notification of its own when
# it cannot launch one — and the first line of the alert is what a person reads
# on a phone before they read anything else, so it has to say which.
case "$type" in
    cannot_launch)
        headline="scripts/quarantine-watch.sh could not start a quarantine investigation on Homelab at all." ;;
    *)
        headline="A quarantine investigation session on Homelab, started unattended by scripts/quarantine-watch.sh, is waiting for a human and has stopped." ;;
esac

log "raising '$CHECK_NAME' (${type:-notification})"

heartbeat "" "Clearing to report that a quarantine investigation needs a human. Nothing has been resolved."

heartbeat "/fail" "$(cat <<BODY
$headline

session:     $session_line
waiting on:  ${type:-unknown}
title:       ${title:-none given}
message:     ${message:-none given}
transcript:  ${transcript:-unknown}

Nothing is investigating that quarantine until this is answered. If there is a session,
attach to it with tmux or steer it from the phone over Remote Control.

If what it needs is something every investigation needs, add it to
deploy/claude/quarantine-investigation.settings.json rather than answering for it once.
See deploy/MONITORING.md.
BODY
)"
