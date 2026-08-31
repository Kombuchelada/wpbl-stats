#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# quarantine-watch: turn a new quarantine into a Claude Code session on Homelab
#
# WHY THIS EXISTS
#   A game the switch names is one that disagrees with the official box score for
#   a reason that may be this site's — its own reading, or nobody's yet — and
#   roughly half of those turn out to be this site's parser rather than bad
#   upstream data (issue #105). The quarantine switch already says so within
#   seconds — but into an inbox, which is where the finding then sits until
#   somebody sits down at the repo. This closes that gap: the same event opens a
#   session that has the repo, the local Archive and `gh`, and is told to
#   investigate, file what it finds, and push a notification to the phone.
#
#   Nothing is held back while it does. Since ADR-0011 the lines a disagreement
#   names publish the league's own figures, so what the session is racing is a
#   possible parser bug and a blocked release, not a hole in the site. That is
#   also why the switch has stopped naming the games whose defect is the feed's
#   (issue #171): there is nothing there for a session to establish and nothing
#   a commit here would fix, and /quarantine already explains them to a reader.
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
#   Each ping body states the *whole* set of games the switch is red about, so
#   this reads the latest ping, diffs the set against the last one it saw, and acts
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
# WHAT THE SESSION IT LAUNCHES IS ALLOWED TO DO
#   deploy/claude/quarantine-investigation.settings.json, passed with --settings,
#   is a tight allowlist: reading this checkout and the second copy of the
#   Archive under $WPBL_DATA_ROOT/backups/wpbl-archive/archive, listing directories,
#   `git ls-files`/`git grep` over the tracked source, the `gh` verbs an
#   investigation files its finding with, scratch space in /tmp, and
#   PushNotification. Anything else stops the session — which, with nobody at the
#   keyboard, looks exactly like a session thinking. So the same file wires Claude
#   Code's `Notification` hook to scripts/quarantine-stall-alert.sh, and a session
#   waiting on a human turns a healthchecks.io switch red instead of waiting for
#   ever (issue #133).
#
# WHY IT PULLS THE ARCHIVE BEFORE IT LAUNCHES
#   The half of an investigation that separates "our parser misread the bytes"
#   from "the provider sent something new" is reading the game's own snapshots,
#   and this checkout's ./archive has been frozen since capture.py stopped on
#   2026-08-14. The live second copy is the nightly pull's, on another disk — and
#   at 04:30 nightly it is structurally stale for the one game that matters here,
#   because a game quarantines within minutes of being ingested, hours before the
#   pull that would fetch it. So a poll with something to investigate runs the
#   full pull first (#148). Three things about that, each deliberate:
#
#     - It does **not** ping ARCHIVE_PULL_HEALTHCHECK_URL. That switch is the
#       dead man's switch on the *nightly* job, and a success ping from here
#       would mask a nightly that had stopped running — the exact
#       believed-in-but-dead second copy the switch exists to catch.
#     - A pull that does not finish cleanly does not stop the launch. The copy
#       lands even when verification errors, and an investigation against a
#       nearly-current Archive beats no investigation at all.
#     - A pull already running is not raced. archive-pull.sh's lock refuses a
#       second one outright, so this waits for the lock to clear and then takes
#       its turn; if it is still held it launches anyway, because a pull is
#       happening either way and the session is not the thing to hold up.
#
#   The one prompt that safety net cannot cover is the workspace trust dialog,
#   which Claude Code shows before it loads the hook that would report it. That
#   is a precondition, checked below, and not something this can rescue.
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
#   QUARANTINE_WATCH_CLAUDE_ARGS  default --remote-control (see below)
#   QUARANTINE_WATCH_CLAUDE_SETTINGS  the session's permission allowlist and
#                               stall hook, default
#                               deploy/claude/quarantine-investigation.settings.json;
#                               empty means the session runs on whatever
#                               settings the machine's user has, which is not
#                               something an unattended session should do
#   QUARANTINE_WATCH_LAUNCH     replaces the launcher entirely; run with the
#                               session name as $1 and the prompt as $2
#   QUARANTINE_WATCH_ARCHIVE_PULL  the pull run before a launch, default
#                               scripts/archive-pull.sh; empty skips it and the
#                               session reads whatever the nightly left behind
#   QUARANTINE_WATCH_PULL_WAIT  seconds to wait for a pull already running,
#                               default 600
#   QUARANTINE_WATCH_PULL_TIMEOUT  seconds before the pull is abandoned and the
#                               session launched anyway, default 1500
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
        QUARANTINE_WATCH_CLAUDE QUARANTINE_WATCH_CLAUDE_ARGS \
        QUARANTINE_WATCH_CLAUDE_SETTINGS QUARANTINE_WATCH_LAUNCH \
        QUARANTINE_WATCH_ARCHIVE_PULL QUARANTINE_WATCH_PULL_WAIT \
        QUARANTINE_WATCH_PULL_TIMEOUT ARCHIVE_PULL_LOCKFILE

    CHECK_NAME="${QUARANTINE_WATCH_CHECK:-wpbl quarantine}"
    API_BASE="$(hc_api_base)"
    STATE_FILE="${QUARANTINE_WATCH_STATE:-${XDG_STATE_HOME:-$HOME/.local/state}/wpbl-stats/quarantine-watch.json}"
    # One alert per spell of being unable to launch, rather than one every five
    # minutes for as long as the condition lasts. Same shape as the dedupe on
    # games: it is the condition that gets reported, not each time it is noticed.
    BLOCKED_FILE="${STATE_FILE%.json}-blocked.txt"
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

    # The allowlist and the stall hook travel separately from CLAUDE_ARGS, and
    # deliberately so: they are not a flag somebody might want to try a run
    # without. A session that loses them does not fail — it stalls at the first
    # `gh issue create` with nobody to answer, which is #133's whole subject.
    # Keeping them off the args seam means changing the args cannot silently
    # take them off too.
    #
    # Not a project .claude/settings.json, because these rules are for the
    # unattended session only. A checked-in project settings file would apply to
    # every interactive session anybody opens in this repo — quietly granting
    # them, and alerting healthchecks.io every time one of them was asked a
    # question. --settings is per-launch, so nothing leaks either way.
    CLAUDE_SETTINGS="${QUARANTINE_WATCH_CLAUDE_SETTINGS-$REPO_ROOT/deploy/claude/quarantine-investigation.settings.json}"

    # Same shape as the settings file above, and for the same reason: an empty
    # value is a deliberate "skip it", an unset one is the default. The lock is
    # archive-pull.sh's own, named here so this can tell "a pull is already
    # running" from "the pull failed" — that script reports both by exiting 1.
    ARCHIVE_PULL="${QUARANTINE_WATCH_ARCHIVE_PULL-$REPO_ROOT/scripts/archive-pull.sh}"
    PULL_LOCKFILE="${ARCHIVE_PULL_LOCKFILE:-/tmp/wpbl-archive-pull.lock}"
    PULL_WAIT="${QUARANTINE_WATCH_PULL_WAIT:-600}"
    PULL_TIMEOUT="${QUARANTINE_WATCH_PULL_TIMEOUT:-1500}"
}

api() { hc_api "$1"; }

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

# The prompt the session wakes up holding. Every backtick in it is escaped, and
# they have to be: the heredoc is unquoted so that $subject and $findings expand,
# which means an unescaped `gh issue create --body-file` is *run* while the prompt
# is being built — the instruction vanishes from the prompt, and the poll shells
# out to gh for its trouble. Not hypothetical: that is how this file was from the
# day it was written until #148, so every session so far was told to write the
# issue body to /tmp and never told what to do with it.
prompt_for() {
    local subject="$1" findings="$2"
    cat <<PROMPT
$subject on wpblstats.com. Nothing is missing from the site because of it: since ADR-0011 the lines a disagreement names publish the league's own figures rather than publishing nothing, and /quarantine lists the game and explains it. What is open is whether this site misread the play-by-play — you were launched because the classification below says it may be ours, and the switch stays silent for a disagreement it can lay at the feed.

This site's own classification of the cause:

$findings

Investigate, starting from that classification rather than from scratch: QuarantineCauses.Explain in src/WpblStats.Core/Curation/QuarantineCauses.cs is what produced it, and it is what /quarantine renders. Roughly half of all causes carry no attribution at all — a bare figure comparison is structurally ambiguous — so establishing whether this one is this site's parser or the league's data is the whole job, using the game's snapshots in the Archive and the site itself. If it is ours, note in the issue that a deploy blocks on it: reconcile-archive fails the release on exactly the shapes attributed to this site. Background: deploy/MONITORING.md, section "The quarantine switch is inside the thing it watches, on purpose".

The Archive is at $WPBL_DATA_ROOT/backups/wpbl-archive/archive — the second copy of the bucket, pulled again in full moments ago so this game is in it. A game's snapshots are $WPBL_DATA_ROOT/backups/wpbl-archive/archive/rest/boxscore/<game id>/<capture timestamp>.json, newest last, and its websocket frames are under ws/<game id>/. The ./archive inside this checkout is a different thing — a working copy frozen on 2026-08-14 — so read the path above and not that one.

Then do both of these, in this order:
1. File a GitHub issue in Kombuchelada/wpbl-stats with what you found — the game, the cause, whether it is ours or the provider's, and what a fix would touch. See docs/agents/issue-tracker.md for the conventions. If it is a new quirk of the upstream feed, quote in the issue the paragraph that should go into docs/api-recon.md; do not edit the file yourself.
2. Send a push notification with the one-line verdict and the issue link.

You were started unattended by scripts/quarantine-watch.sh; nobody is watching the terminal. Do not change code, deploy, or close anything without being asked — investigate, write it up, and wait.

This checkout is read-only to you, and the Archive is the second copy of data that exists nowhere else, so change nothing under either; scratch files go in /tmp. Write the issue body to a file under /tmp and pass it as \`gh issue create --body-file\`, rather than as a multi-line argument the allowlist may not recognise.

How to look things up, because this session has no Grep tool and no Glob tool, and the shell deliberately has no file readers on your allowlist — jq, cat, head and their kind would reach round the rules that keep this checkout's secrets away from you:

- File contents, in the checkout and in the Archive: the Read tool, by path.
- What is in a directory: \`ls\`, which reads no file's contents and is how you find a snapshot's timestamped filename.
- The source tree: \`git grep\` for content and \`git ls-files\` for paths, so the class an investigation is about is one command away rather than a guess at a path. Search the tracked tree with them and nothing else — they are on the allowlist to find code, not to reach round the rules that keep this checkout's secrets away from you.

You are running on a deliberately tight allowlist (deploy/claude/quarantine-investigation.settings.json), and anything outside it stops you dead and pages a human, so if you need something you have not got, say so in the issue and stop rather than working around it.
PROMPT
}

# The Archive as it is now, rather than as the 04:30 pull left it — the game a
# poll is about is hours younger than the nightly that would have fetched it, so
# without this the one game an investigation needs is the one game missing (#148).
#
# Every path out of here launches the session. A pull is worth minutes of latency
# on an alert nobody was going to read for hours; it is not worth an investigation
# that never happens, and it is emphatically not worth the nightly's dead-man's
# switch being told a job ran when no job ran.
pull_archive() {
    if [ -z "$ARCHIVE_PULL" ]; then
        log "no Archive pull configured — the session reads whatever is already on disk"
        return 0
    fi

    if [ "${DRY_RUN:-0}" = "1" ]; then
        log "DRY_RUN: would pull the Archive before launching"
        return 0
    fi

    if [ ! -x "$ARCHIVE_PULL" ]; then
        log "WARNING: no runnable pull at $ARCHIVE_PULL — the session reads whatever is already on disk"
        return 0
    fi

    # Asked before running rather than read out of a failure afterwards: the pull
    # refuses a concurrent run by exiting 1, which is the same thing it does when a
    # disk is missing, and treating those alike would either hide a real fault or
    # invent one every time the nightly overran.
    #
    # The lock is taken and released to ask the question, so a pull starting in the
    # gap still loses the race and still logs "did not finish cleanly" — this
    # narrows that window rather than closing it. Closing it would mean holding the
    # lock here and running the pull with ARCHIVE_PULL_LOCKED=1, which reaches into
    # that script's re-exec marker; a rare misleading WARNING is the better trade,
    # because the launch happens either way.
    if [ ! -x /usr/bin/flock ]; then
        # Said out loud rather than folded into "a pull already holds the lock",
        # which is what suppressing this probe's stderr used to make it look like.
        log "WARNING: no /usr/bin/flock here, so a pull already running cannot be waited for"
    elif ! /usr/bin/flock -n "$PULL_LOCKFILE" true; then
        log "a pull already holds $PULL_LOCKFILE — waiting up to ${PULL_WAIT}s for it rather than racing it"
        if ! /usr/bin/flock -w "$PULL_WAIT" "$PULL_LOCKFILE" true; then
            # Returning rather than falling through: a pull started now would be
            # refused by the lock and log a failure that means nothing except that
            # the other pull is still going. A pull is happening either way, which
            # is the whole reason waiting was the right answer to a held lock.
            log "WARNING: still held after ${PULL_WAIT}s — launching against whatever that pull has written so far"
            return 0
        fi
    fi

    log "pulling the Archive so the game under investigation is in it"
    # The switch is emptied rather than left alone, and an empty value beats .env
    # (archive-lib.sh's load_env) precisely so that it can be. ARCHIVE_PULL_HEALTHCHECK_URL
    # watches the *nightly*: a success ping from here would keep it green through a
    # nightly that had stopped running, which is the believed-in-but-dead second
    # copy the whole switch exists to catch. `timeout` bounds this from the script's
    # own side, so a hung transfer is a late session rather than a unit systemd
    # kills halfway through launching one — and it bounds the whole tree rather
    # than the wrapper: with no --foreground it runs the command in its own process
    # group and signals the group, so the flock and the rclone under
    # archive-pull.sh's re-exec go with it. Checked by hand on 2026-08-18, because
    # the re-exec makes it look as though they would be orphaned.
    if ARCHIVE_PULL_HEALTHCHECK_URL= timeout "$PULL_TIMEOUT" "$ARCHIVE_PULL"; then
        log "the Archive is current"
    else
        log "WARNING: the pull did not finish cleanly (exit $?) — launching anyway, because the copy lands even when the verification does not"
    fi
}

# An investigation that could not be started is the same failure as one that
# stalls, seen a second earlier, so it goes to the same switch — see
# scripts/quarantine-stall-alert.sh, which this hands a notification of its own
# making. Latched: the first poll to hit the condition raises it, and the ones
# that follow only say so in the journal.
report_blocked() {
    local reason="$1"
    log "WARNING: $reason"
    [ ! -f "$BLOCKED_FILE" ] || return 0
    [ "${DRY_RUN:-0}" != "1" ] || return 0

    mkdir -p "$(dirname "$BLOCKED_FILE")"
    printf '%s\n%s\n' "$(date -Iseconds)" "$reason" >"$BLOCKED_FILE"
    jq -n --arg message "$reason" '{
            notification_type: "cannot_launch",
            notification_title: "quarantine-watch could not start an investigation",
            notification_message: $message
        }' \
        | "$REPO_ROOT/scripts/quarantine-stall-alert.sh" \
        || log "WARNING: could not raise the switch either — nothing outside this journal knows"
}

# Claude Code asks whether you trust a folder the first time it opens one, and
# it asks *before* it loads anything from that folder — including the hook that
# would report the stall. So an untrusted checkout is the one failure this whole
# design cannot report from inside the session: it was verified on 2026-08-15
# that a session launched into one sits at the dialog with no notification of any
# kind. Hence a precondition rather than a safety net.
#
# Named for the answer it is sure of. Unknown is not untrusted: if the config
# file is missing, or its shape has moved on, this says nothing and the launch
# goes ahead — grounding the feature over a renamed JSON key would be a worse
# failure than the one being guarded against.
workspace_untrusted() {
    local config="${CLAUDE_CONFIG_DIR:-$HOME}/.claude.json"
    [ -f "$config" ] || return 1
    jq -e 'has("projects")' "$config" >/dev/null 2>&1 || return 1
    ! jq -e --arg repo "$REPO_ROOT" \
        '.projects[$repo].hasTrustDialogAccepted == true' "$config" >/dev/null 2>&1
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
        [ "${DRY_RUN:-0}" = "1" ] || rm -f "$BLOCKED_FILE"
        return 0
    fi

    report_blocked "could not start $session — $* stay(s) new and the next poll tries again"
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

    if workspace_untrusted; then
        report_blocked "Claude Code has not been told it trusts $REPO_ROOT, so a session launched there would sit at the trust dialog with nobody to answer it and no hook loaded to say so. Run \`claude\` once in that directory and accept, or set projects[\"$REPO_ROOT\"].hasTrustDialogAccepted to true in ~/.claude.json."
        return 1
    fi

    # An investigation already open for this game is the answer to "has this been
    # looked at" — a second session would race the first one to file the issue.
    if tmux has-session -t "=$session" 2>/dev/null; then
        log "a session named $session is already open — leaving it alone"
        return 0
    fi

    local settings=""
    if [ -n "$CLAUDE_SETTINGS" ]; then
        # Reported rather than merely refused: a settings file that has moved is
        # the likeliest misconfiguration there is, and launching without it would
        # start a session that stalls at the first `gh issue create` with no hook
        # loaded to say so — which is the failure this whole file is about.
        if [ ! -f "$CLAUDE_SETTINGS" ]; then
            report_blocked "no settings file at $CLAUDE_SETTINGS, so $session would run unattended with no allowlist and no stall alert (deploy/MONITORING.md)"
            return 1
        fi
        settings="--settings $(shquote "$CLAUDE_SETTINGS") "
    else
        log "WARNING: QUARANTINE_WATCH_CLAUDE_SETTINGS is empty — $session runs with no allowlist and no stall alert"
    fi

    mkdir -p "$LOG_DIR"
    tmux new-session -d -s "$session" -c "$REPO_ROOT" \
        "$CLAUDE_BIN $CLAUDE_ARGS $settings$(shquote "$prompt")" \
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

    # Once, here, rather than per session: a slate that quarantined together needs
    # the same Archive, and the games are all in the same pull.
    pull_archive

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
    if workspace_untrusted; then
        echo "workspace trust: NOT accepted for $REPO_ROOT — a launched session would sit at"
        echo "  the trust dialog, which is shown before the hook that would report it. Run"
        echo "  \`claude\` there once and accept."
    else
        echo "workspace trust: nothing to answer at launch"
    fi
    if [ -f "$BLOCKED_FILE" ]; then
        echo
        echo "blocked ($BLOCKED_FILE):"
        sed 's/^/  /' "$BLOCKED_FILE"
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
