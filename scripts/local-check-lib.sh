#!/usr/bin/env bash
# Shared plumbing for the local gate (docs/adr/0013): scripts/check.sh writes a
# verdict on a commit, and .githooks/pre-push, scripts/merge.sh and
# scripts/ship.sh read it back. Sourced, never executed.
#
# The verdict is a GitHub *commit status*, because nothing else on a private
# repo without a paid plan is both free and visible on the PR page. It is
# keyed by commit, not by branch, so a result belongs to exactly the tree it
# ran on, and a merge commit needs a run of its own.
#
# What the readers need from a verdict is two facts, and the description is
# where they live, in one fixed shape that check.sh writes and this parses:
#
#   <label> · <N> tests · archive gate <M>        the gate ran, M tests
#   <label> · <N> tests · archive gate skipped    no archive mirror in this clone
#
# <label> is local_check_host_label below: a role, never a hostname.
#
# Change the shape, change local_check_archive_gate with it.

# The status context. One name, so a reader can never pick up some other
# check's green.
LOCAL_CHECK_CONTEXT=local/check

# Where the archive gate reads the corpus: the homelab's nightly mirror of the
# bucket (ARCHIVE_PULL_DEST in scripts/archive-pull.sh). The clone on that
# machine says where it is in its own git config, never in the tree:
#
#   git config wpbl.archiveGate /path/to/the/mirror
#
# Git config is shared by every worktree of a clone and is never committed. A
# clone without it skips the gate, and says so in the verdict.
local_check_gate_archive() {
    git config --get wpbl.archiveGate 2>/dev/null || true
}

# local_check_host_label
#   The name a verdict opens with. A commit status is visible to anyone who can
#   see the repository, so this is a role and never a hostname: "homelab" on the
#   clone with wpbl.archiveGate set, the one whose mirror the nightly pull keeps
#   current, and "dev" anywhere else.
local_check_host_label() {
    if [ -n "$(local_check_gate_archive)" ]; then
        printf 'homelab\n'
    else
        printf 'dev\n'
    fi
}

# local_check_archive_dir
#   Prints the archive mirror this machine has, or nothing when it has none.
#   WPBL_ARCHIVE_DIR names one explicitly, and a named directory that is not
#   there is an error (says so, returns 1), never a quiet "no mirror here": that
#   is the mistake the old CI job refused too, because a gate that falls back to
#   skipping is a green run that checked nothing. check.sh asks this to decide
#   whether to run the gate, and the pre-push hook to decide whether to demand it,
#   so the two can never disagree about what "this machine has the mirror" means.
local_check_archive_dir() {
    if [ -n "${WPBL_ARCHIVE_DIR-}" ]; then
        if [ ! -d "$WPBL_ARCHIVE_DIR" ]; then
            printf 'WPBL_ARCHIVE_DIR names %s, which does not exist\n' "$WPBL_ARCHIVE_DIR" >&2
            return 1
        fi
        printf '%s\n' "$WPBL_ARCHIVE_DIR"
    else
        local gate
        gate="$(local_check_gate_archive)"
        [ -n "$gate" ] || return 0
        if [ ! -d "$gate" ]; then
            printf 'git config wpbl.archiveGate names %s, which does not exist\n' "$gate" >&2
            return 1
        fi
        printf '%s\n' "$gate"
    fi
}

# local_check_read <sha>
#   Prints "<state>\t<description>" of the newest local/check status on <sha>,
#   or nothing when there is none (or GitHub has never seen the commit). The
#   combined-status endpoint already reduces to the newest status per context,
#   so a failure posted after a success is the answer, not the older green.
#
#   `gh api` writes an error's JSON body to stdout, not stderr, so the output is
#   kept only when the call succeeded: an unknown commit must read as "no
#   verdict", never as a line a caller might parse.
local_check_read() {
    local out
    out="$(gh api "repos/{owner}/{repo}/commits/$1/status" \
        --jq ".statuses[] | select(.context == \"$LOCAL_CHECK_CONTEXT\") | [.state, .description] | @tsv" \
        2>/dev/null)" || return 0
    [ -z "$out" ] || printf '%s\n' "$out"
}

# local_check_archive_gate <description>
#   Prints how many archive-gate tests the verdict counted, or nothing when the
#   gate was skipped or the description is not one check.sh wrote. Zero is
#   printed as nothing: a gate that ran no tests did not run (the zero-tests
#   guard in check.sh should never let one through, and this does not trust it).
local_check_archive_gate() {
    local n
    n="$(printf '%s' "$1" | sed -n 's/.*archive gate \([0-9][0-9]*\).*/\1/p')"
    [ -n "$n" ] && [ "$n" -gt 0 ] && printf '%s\n' "$n"
    return 0
}

# local_check_judge <sha> <require_gate>
#   Whether <sha>'s verdict opens the way: its local/check is success and, when
#   <require_gate> is 1, it counted archive-gate tests. Yes: prints the
#   description, returns 0. No: prints why, as one sentence naming <sha> with no
#   full stop, and returns 1; the caller says what to do about it. The pre-push
#   hook and ship.sh both judge through this, so "green" means one thing to both.
#   No verdict and an unreachable GitHub look the same from here (see
#   local_check_read), so the reason names both.
local_check_judge() {
    local verdict state description
    verdict="$(local_check_read "$1")"
    if [ -z "$verdict" ]; then
        printf '%s has no %s verdict (or GitHub could not be asked)\n' "$1" "$LOCAL_CHECK_CONTEXT"
        return 1
    fi
    state="${verdict%%$'\t'*}"
    description="${verdict#*$'\t'}"
    if [ "$state" != success ]; then
        printf '%s on %s says %s (%s)\n' "$LOCAL_CHECK_CONTEXT" "$1" "$state" "$description"
        return 1
    fi
    if [ "$2" = 1 ] && [ -z "$(local_check_archive_gate "$description")" ]; then
        printf '%s on %s is green but did not run the archive gate (%s)\n' \
            "$LOCAL_CHECK_CONTEXT" "$1" "$description"
        return 1
    fi
    # The gate counts only on the homelab, the one machine whose mirror the nightly
    # pull refreshes. Another machine can hold a one-off copy, and its "archive gate N"
    # would compare the build to stale data (#244 review). check.sh opens the
    # description with local_check_host_label.
    if [ "$2" = 1 ] && [ "${description%% ·*}" != homelab ]; then
        printf '%s on %s ran the archive gate, but it was not run on Homelab, whose mirror is the only one kept current (%s)\n' \
            "$LOCAL_CHECK_CONTEXT" "$1" "$description"
        return 1
    fi
    printf '%s\n' "$description"
}
