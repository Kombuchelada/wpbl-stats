#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# check: the one gate — run the suite on HEAD and post the verdict to GitHub
#
# WHY THIS EXISTS
#   Nothing runs on GitHub any more (ADR-0013, #243). The runners were offline,
#   the hosted fallback could not pull the pinned MinIO image (#241), and a
#   private repo without a paid plan gets no branch protection to make a red
#   run mean anything. So the gate is this script, run where the suite works,
#   and its verdict is a GitHub *commit status* — free, and shown on the PR
#   page — under the context `local/check`. The pre-push hook, merge.sh and
#   ship.sh read it back through scripts/local-check-lib.sh, which also owns
#   the description's shape.
#
# USAGE
#   scripts/check.sh               the gate: the full suite, then the archive
#                                  gate where this machine has the mirror
#   scripts/check.sh --few-cores   the canary: the full suite on two cores
#
#   WPBL_ARCHIVE_DIR=<dir>  read the archive gate's corpus from <dir> rather
#                           than `git config wpbl.archiveGate`. A named directory
#                           that does not exist is refused, never skipped.
#
#   Runs from any checkout of this repo, on its HEAD, which may be detached.
#
# A VERDICT BELONGS TO A COMMIT
#   So a dirty tree — tracked changes, or untracked files git does not ignore —
#   is refused before anything runs or is posted. A run over uncommitted edits
#   would paint the commit green for code it does not contain.
#
# GITHUB HAS TO HAVE SEEN THE COMMIT
#   A status on a commit GitHub does not know is a 422, and an unpushed branch
#   is exactly that. So the commit goes up as refs/local-check/<sha> — not a
#   branch, so it triggers nothing — the statuses land, and the ref is deleted.
#   The status survives the ref (verified 2026-11-15).
#
# PENDING, THEN THE VERDICT
#   `pending` goes up first so the PR page shows a run in progress. Whatever
#   stops the run early — a failure, ^C — replaces it with `failure`, so a
#   pending status is only ever a run that is still going.
#
# THE TWO RUNS, AND THE ZERO-TESTS GUARD
#   The full suite runs on the committed fixtures (WPBL_ARCHIVE_DIR unset, as
#   in the old CI `test` job). Then, if this machine has the archive mirror,
#   the archive gate: ReconciliationTests over every archived game, the deploy
#   gate ship.sh insists on. Both counts are read back out of their trx logs,
#   and zero is a failure: `dotnet test` exits 0 when a filter matches nothing,
#   so renaming ReconciliationTests would otherwise turn the gate into a green
#   run that checked nothing. Since ADR-0011 a red gate means a parser
#   regression, not a defect in the league's feed.
#
# --few-cores REPLACES THE HOSTED CANARY
#   A two-core runner found the harness race of d2235dd that a 32-core box
#   hid every time. This pins the suite to cores 0 and 1 with taskset, skips
#   the archive gate, and posts under `local/few-cores` — never `local/check`,
#   so its green can never stand in for the gate's.
# ---------------------------------------------------------------------------
set -euo pipefail

# shellcheck source=scripts/local-check-lib.sh
source "$(dirname "${BASH_SOURCE[0]}")/local-check-lib.sh"

die() { printf 'check.sh: %s\n' "$*" >&2; exit 1; }

few_cores=0
case "${1-}" in
    "") ;;
    --few-cores) few_cores=1 ;;
    -h|--help) sed -n '2,/^# ----/s/^# \{0,1\}//p' "${BASH_SOURCE[0]}"; exit 0 ;;
    *) die "unknown argument '$1' (see --help)" ;;
esac
[ $# -le 1 ] || die "one argument at most (see --help)"

root="$(git rev-parse --show-toplevel 2>/dev/null)" || die "not inside a git checkout"
cd "$root"

if [ -n "$(git status --porcelain --untracked-files=normal)" ]; then
    git status --short --untracked-files=normal >&2
    die "the tree is dirty; commit first, so the verdict belongs to a commit and nothing else"
fi

sha="$(git rev-parse HEAD)"
host="$(local_check_host_label)"

if [ "$few_cores" = 1 ]; then
    context=local/few-cores
    archive=""
    runner=(taskset -c "0,1" dotnet test)
else
    context="$LOCAL_CHECK_CONTEXT"
    archive="$(local_check_archive_dir)" || die "refusing to run: a named archive that is missing is a mistake, not a machine without the mirror"
    runner=(dotnet test)
fi

results="$(mktemp -d "${TMPDIR:-/tmp}/check.XXXXXX")"
pushed_ref=""
pending=0

# post <state> <description>
post() {
    local out
    if ! out="$(gh api -X POST "repos/{owner}/{repo}/statuses/$sha" \
        -f state="$1" -f context="$context" -f description="$2")"; then
        printf '%s\n' "$out" >&2
        return 1
    fi
}

# Runs on every exit. A run that posted pending and then stopped without a
# verdict says so, rather than leaving "in progress" on the PR for ever. The
# ref, if this run pushed one, goes only after the last status is up.
finish() {
    local code=$?
    trap - EXIT INT TERM
    if [ "$pending" = 1 ]; then
        post failure "$host · stopped before a verdict" || true
        echo "check.sh: stopped before a verdict; $context on $sha is failure" >&2
    fi
    if [ -n "$pushed_ref" ]; then
        git push -q origin ":$pushed_ref" \
            || echo "check.sh: could not delete $pushed_ref on origin; delete it by hand" >&2
    fi
    rm -rf "$results"
    exit "$code"
}
trap finish EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

# verdict <state> <description>: post it, say it, and exit with it. Pending is
# replaced only once the verdict is up: if GitHub refuses it, finish still owes
# the PR a failure.
verdict() {
    post "$1" "$2" || die "the run finished ($1: $2) but the status could not be posted"
    pending=0
    printf '\n%s: %s on %s — %s\n' "$context" "$1" "$sha" "$2"
    [ "$1" = success ]
}

# count <dir> <attribute>: the sum of that trx counter across the logs in
# <dir>, or nothing when there is no log at all.
count() {
    find "$1" -name '*.trx' -exec grep -ho "<Counters [^>]*" {} + 2>/dev/null \
        | grep -o " $2=\"[0-9]*\"" | tr -dc '0-9\n' \
        | awk '{ n += $1 } END { if (NR) print n }' || true
}

if ! gh api "repos/{owner}/{repo}/commits/$sha" >/dev/null 2>&1; then
    echo "GitHub has not seen $sha; pushing it as refs/local-check/$sha for the status"
    git push -q origin "${sha}:refs/local-check/${sha}" || die "could not push $sha to origin"
    pushed_ref="refs/local-check/$sha"
fi

post pending "$host · running" || die "could not post a pending status on $sha"
pending=1

# --- the full suite, on the fixtures -----------------------------------------
code=0
env -u WPBL_ARCHIVE_DIR "${runner[@]}" \
    --results-directory "$results/suite" --logger "trx;LogFileName=suite.trx" || code=$?
tests="$(count "$results/suite" executed)"
if [ -z "$tests" ]; then
    verdict failure "$host · dotnet test failed before any test ran"; exit 1
elif [ "$code" -ne 0 ]; then
    verdict failure "$host · tests failed: $(count "$results/suite" failed) of $tests"; exit 1
elif [ "$tests" -eq 0 ]; then
    verdict failure "$host · the suite ran no tests"; exit 1
fi

if [ "$few_cores" = 1 ]; then
    verdict success "$host · $tests tests · 2 cores"; exit 0
fi
if [ -z "$archive" ]; then
    echo "no archive mirror on $host; skipping the archive gate"
    verdict success "$host · $tests tests · archive gate skipped"; exit 0
fi

# --- the archive gate, on the mirror -----------------------------------------
code=0
WPBL_ARCHIVE_DIR="$archive" dotnet test --filter "FullyQualifiedName~ReconciliationTests" \
    --results-directory "$results/gate" --logger "trx;LogFileName=gate.trx" || code=$?
gate="$(count "$results/gate" executed)"
if [ -z "$gate" ]; then
    verdict failure "$host · $tests tests · archive gate failed before any test ran"; exit 1
elif [ "$code" -ne 0 ]; then
    verdict failure "$host · $tests tests · archive gate failed: $(count "$results/gate" failed) of $gate"; exit 1
elif [ "$gate" -eq 0 ]; then
    verdict failure "$host · $tests tests · archive gate ran no tests (has ReconciliationTests moved?)"; exit 1
fi

verdict success "$host · $tests tests · archive gate $gate"
