#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# ship: build one commit of main here and put it on the droplet
#
# WHY THIS EXISTS
#   It is the only path to production (#243). Until 2026-11 that path was CI:
#   GitHub built the images, pushed them to GHCR and ran deploy.sh with a token
#   for the pull. CI left GitHub (docs/adr/0013), so the same three steps run
#   from a checkout instead, and this script is what they look like — versioned,
#   gated, and identical every time.
#
# THE GATE, CHECKED BEFORE DOCKER OR SSH IS TOUCHED
#   A commit ships only when all three hold, and each refusal says which:
#     - it is on origin/main. The box fetches main to check the commit out
#       (deploy.sh), and nothing reaches production that main does not hold;
#     - its local/check verdict is success (scripts/local-check-lib.sh);
#     - that verdict counted archive-gate tests. The deploy gate IS the archive
#       gate: it is the only check that runs a build against the real corpus,
#       and a green suite that skipped it (no mirror on the machine that ran it)
#       is not shippable. Run scripts/check.sh on the commit, on Homelab.
#
# IT BUILDS THE COMMIT, NEVER THE WORKING TREE
#   The image comes from a temporary detached worktree at exactly that commit,
#   removed on exit, so an uncommitted edit in this checkout cannot ride along
#   under a tag that names a commit it is not in. Nothing is ever built on the
#   box.
#
# THE IMAGE TAG IS THE CONTRACT WITH THE BOX
#   ghcr.io/kombuchelada/wpbl-stats/web:sha-<full sha>, and .../capture:sha-<full
#   sha>. deploy.sh and capture.sh rebuild that name from the sha they are given
#   and, with no token on stdin, take it from the box's image cache, which is
#   where `docker save | ssh docker load` puts it. The name still says ghcr.io
#   because that is what they look for; nothing is pushed to or pulled from a
#   registry, and there is no registry credential anywhere in this path. Change
#   the name here, change IMAGE_REPO in both of those with it.
#
#   deploy.sh is run with `ssh -n` and stdin from /dev/null: it reads stdin as a
#   registry token, and whatever this script's caller had on its stdin is not one.
#
# --capture
#   Ships the capture image instead and runs deploy/capture.sh as root, which it
#   needs (/etc/wpbl/capture.env is root-only). Capture is the irreplaceable half
#   of the pipeline (ADR-0003): run this by hand, at an hour with no game on.
#   capture.sh's own in-progress guard still applies; this does not replace it.
#
# USAGE
#   ./scripts/ship.sh                  # origin/main, after a fetch
#   ./scripts/ship.sh <sha>            # any commit on origin/main; a rollback
#   ./scripts/ship.sh --capture [<sha>]
#
#   Run from a checkout of this repo. WPBL_SHIP_HOST overrides the droplet's
#   MagicDNS name (wpbl-stats-1).
# ---------------------------------------------------------------------------
set -euo pipefail

# shellcheck source=scripts/local-check-lib.sh
. "$(dirname "${BASH_SOURCE[0]}")/local-check-lib.sh"

IMAGE_REPO=ghcr.io/kombuchelada/wpbl-stats
HOST="${WPBL_SHIP_HOST:-wpbl-stats-1}"

log() { printf '[ship %s] %s\n' "$(date '+%H:%M:%S %Z')" "$*"; }
fail() { printf '[ship] ERROR: %s\n' "$*" >&2; exit 1; }
refuse() { printf '[ship] REFUSED: %s\n' "$*" >&2; exit 1; }

target=web
rev=
for arg in "$@"; do
    case "$arg" in
        --capture) target=capture ;;
        -*) fail "usage: ship.sh [--capture] [<sha>]" ;;
        *) [ -z "$rev" ] || fail "usage: ship.sh [--capture] [<sha>]"; rev="$arg" ;;
    esac
done

git fetch --quiet origin || fail "git fetch origin failed"
rev="${rev:-origin/main}"
SHA="$(git rev-parse --quiet --verify "${rev}^{commit}")" || fail "$rev is not a commit in this repository"

# --- The gate ----------------------------------------------------------------
git merge-base --is-ancestor "$SHA" origin/main \
    || refuse "$SHA is not on origin/main. Production runs main and nothing else:
       merge it first (scripts/merge.sh), then ship the merge commit."

verdict="$(local_check_read "$SHA")"
[ -n "$verdict" ] \
    || refuse "$SHA has no local/check verdict. Run scripts/check.sh on that commit,
       on Homelab, so the archive gate runs too."

state="${verdict%%$'\t'*}"
description="${verdict#*$'\t'}"
[ "$state" = success ] \
    || refuse "local/check on $SHA says $state ($description). Fix it, then run
       scripts/check.sh on the fixed commit, on Homelab."

gate="$(local_check_archive_gate "$description")"
[ -n "$gate" ] \
    || refuse "local/check on $SHA is green but did not run the archive gate
       ($description). The deploy gate is the archive gate: run scripts/check.sh
       on that commit on Homelab, where the archive mirror is."

log "$SHA: $description"

# --- Build, from the commit --------------------------------------------------
tag="$IMAGE_REPO/$target:sha-$SHA"
build_dir="$(mktemp -d "${TMPDIR:-/tmp}/wpbl-ship.XXXXXX")"
cleanup() {
    git worktree remove --force "$build_dir" 2>/dev/null \
        || { rm -rf "$build_dir"; git worktree prune; }
}
trap cleanup EXIT
git worktree add --quiet --detach "$build_dir" "$SHA"

log "building $tag"
docker build --target "$target" -t "$tag" "$build_dir"

# --- Ship --------------------------------------------------------------------
log "loading $tag on $HOST"
docker save "$tag" | gzip | ssh "deploy@$HOST" 'gunzip | docker load'

if [ "$target" = web ]; then
    log "deploying $SHA"
    ssh -n "deploy@$HOST" /opt/wpbl-stats/deploy/deploy.sh "$SHA" </dev/null
else
    log "starting capture at $SHA"
    ssh -n "root@$HOST" /opt/wpbl-stats/deploy/capture.sh "$SHA" </dev/null
fi
log "shipped $SHA"
