#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# capture: put one commit's capture service on the droplet, on purpose
#
# WHY THIS IS NOT deploy.sh
#   Capture is the irreplaceable half of the pipeline: while a game is on, the
#   frames it is holding a socket for exist nowhere else, and a restart loses
#   the ones that arrive while it is down (ADR-0003). So it is not shipped with
#   web, not deployed by pushing to main, and not in the web stack file at all.
#   Bringing it up is a human act at an hour with no game on, and this script is
#   what that act looks like — versioned, reviewable, and the same at 2am.
#
# RUN IT AS ROOT
#   /etc/wpbl/capture.env is 0600 root-only because it holds the read-write
#   Spaces key, and compose reads env_file: as the calling user. The deploy user
#   — the web deploy's identity — deliberately cannot read it.
#
# IT DOES NOT MOVE THE CHECKOUT
#   deploy.sh checks out the commit it deploys; this materialises its stack file
#   from the commit instead, leaving the working tree alone. Capture's deployed
#   commit and the web stack's are allowed to differ by days, and neither should
#   silently drag the other along.
#
# USAGE
#   The way to run it, from a checkout on Homelab: it gates the commit, builds
#   the image, loads it onto this box and then runs this script as root:
#     scripts/ship.sh --capture [<sha>]
#
#   By hand on the box, for an image already in its cache (a rollback, or a
#   rerun after ship.sh has loaded it):
#     ssh -n root@wpbl-stats-1 /opt/wpbl-stats/deploy/capture.sh <commit-sha>
#
#   Legacy, for an image that is only in a registry (GHCR, from before ADR-0013):
#     gh auth token | ssh root@wpbl-stats-1 '/opt/wpbl-stats/deploy/capture.sh <sha>'
#
#   Any revision git can resolve — a short sha is fine, and is expanded before it
#   reaches an image tag.
#
#   The token, if any, is read from stdin exactly as deploy.sh reads it: this box
#   holds no registry credential of its own (deploy/README.md). Without one the
#   image must already be in the local cache — and `-n` matters there, because
#   without it ssh hands your terminal to the script as the stdin it reads that
#   token from, and the next line you type is what it tries to log in with.
#
#   Stopping capture is the same act in reverse, and just as deliberate:
#     docker compose -p wpbl-capture stop
# ---------------------------------------------------------------------------
set -euo pipefail

REGISTRY=ghcr.io
REGISTRY_USER=Kombuchelada
# Must match scripts/ship.sh's IMAGE_REPO and its `sha-` tag.
IMAGE_REPO="$REGISTRY/kombuchelada/wpbl-stats/capture"
ENV_FILE=/etc/wpbl/capture.env
WORKING_COPY=/var/lib/wpbl/archive
FEED_URL="https://stats.womensprobaseballleague.com/v1/games?limit=1000"

log() { printf '[capture %s] %s\n' "$(date -u +%H:%M:%SZ)" "$*"; }
fail() { printf '[capture] ERROR: %s\n' "$*" >&2; exit 1; }

SHA="${1:-}"
[ -n "$SHA" ] || fail "usage: capture.sh <commit-sha>"

REPO_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# Outside the checkout, which a web deploy rewrites underneath this: what capture is
# running has to survive the tree it was read from moving on without it.
STATE_DIR=/var/lib/wpbl/capture-deploy
COMPOSE_FILE="$STATE_DIR/docker-compose.capture.yml"

[ -r "$ENV_FILE" ] || fail "cannot read $ENV_FILE — run this as root (deploy/capture.env.example)"
grep -q '^Capture__HeartbeatUrl=.\+' "$ENV_FILE" \
    || log "WARNING: no Capture__HeartbeatUrl in $ENV_FILE — nothing will be watching this capture"

# --- Is a game on right now? -------------------------------------------------
# The one check worth making before restarting this process. Advisory, not a
# gate: the feed being unreachable is also a moment someone might legitimately
# need to restart capture, and a script that refuses then is a script that gets
# worked around with `docker` directly.
# Asked for with a limit, because the endpoint serves 50 unasked and gives no
# total: an unpaged read of it cannot see a game at the end of the season, which
# is exactly when this guard matters most (docs/api-recon.md, PR #205).
if LIVE="$(curl -fsS --max-time 10 "$FEED_URL" 2>/dev/null)"; then
    # Only the status fields. A team called "In Progress" is not the concern; a
    # guard that matches anywhere in an 80 KB body is one that eventually refuses
    # for a reason nobody can find, and gets worked around with `docker` directly.
    if printf '%s' "$LIVE" | grep -o '"status":"[^"]*"' | grep -qi 'in progress'; then
        [ "${FORCE:-0}" = 1 ] || fail "a game is in progress right now. Restarting capture
       loses the frames that arrive while it is down, and they exist nowhere
       else. Wait for the game to end, or FORCE=1 if you mean it."
        log "WARNING: a game is in progress and FORCE=1 was set — frames will be lost"
    fi
else
    log "WARNING: could not read the schedule; cannot tell whether a game is on"
fi

# --- Half one: the stack file, from the commit -------------------------------
# Git runs as `deploy` even though the rest of this script is root: the checkout
# belongs to that user and so does the read-only GitHub deploy key
# (deploy/README.md). Root holds no GitHub identity on this box, deliberately —
# so a root git fetch would fail on authentication even if it were not refused
# for the ownership mismatch first.
git_repo() {
    if [ "$(id -un)" = deploy ]; then
        git -C "$REPO_DIR" "$@"
    else
        sudo -u deploy git -C "$REPO_DIR" "$@"
    fi
}

log "fetching $SHA"
git_repo fetch --quiet origin main || fail "git fetch failed — is the deploy key still on this box?"
# Expanded, not just validated. Everything below addresses the commit by its full hash,
# because ship.sh tags images with the full sha while git resolves a short one
# happily: an abbreviated argument would otherwise pass every check here and then fail at
# the pull, which is halfway through and the least useful place to find out.
FULL_SHA="$(git_repo rev-parse --quiet --verify "$SHA^{commit}")" \
    || fail "$SHA is not a commit in this repository"

mkdir -p "$STATE_DIR" "$WORKING_COPY"
# Through a temporary file: a redirect truncates its target before git runs, so
# a bad commit would leave the box holding an empty stack file describing the
# capture that is currently running.
git_repo show "$FULL_SHA:deploy/docker-compose.capture.yml" > "$COMPOSE_FILE.part" \
    || fail "$SHA has no deploy/docker-compose.capture.yml"
mv "$COMPOSE_FILE.part" "$COMPOSE_FILE"

export WPBL_CAPTURE_IMAGE="$IMAGE_REPO:sha-$FULL_SHA"
log "deploying $WPBL_CAPTURE_IMAGE"

compose() { docker compose --env-file "$ENV_FILE" -f "$COMPOSE_FILE" "$@"; }

# --- Half two: the image -----------------------------------------------------
TOKEN=""
if [ ! -t 0 ]; then
    read -r -t 10 TOKEN || true
fi

if [ -n "$TOKEN" ]; then
    trap 'docker logout "$REGISTRY" >/dev/null 2>&1 || true' EXIT
    printf '%s' "$TOKEN" | docker login "$REGISTRY" -u "$REGISTRY_USER" --password-stdin >/dev/null \
        || fail "docker login to $REGISTRY failed"
    TOKEN=""
    log "pulling capture"
    compose pull capture || fail "pull of $WPBL_CAPTURE_IMAGE failed"
elif compose pull capture; then
    log "pulled with credentials already on the box"
elif docker image inspect "$WPBL_CAPTURE_IMAGE" >/dev/null 2>&1; then
    log "cannot pull, but $WPBL_CAPTURE_IMAGE is in the local cache; using that"
else
    fail "no registry token on stdin, and $WPBL_CAPTURE_IMAGE can neither be pulled
       nor found in the local cache. From a machine with credentials:
         gh auth token | ssh root@wpbl-stats-1 '$0 $SHA'"
fi

# --- Bring it up -------------------------------------------------------------
log "up"
compose up -d || fail "compose up failed"

# --- Did it stay up? ---------------------------------------------------------
# There is no healthcheck to wait on — capture serves nothing (see the stack
# file) — so what is checked here is the one thing a container can be asked
# locally: that it is still running a moment later, rather than crash-looping on
# a bad key or a working copy it cannot write to. Whether it is *recording* is
# the dead-man's switch's question, and the answer takes minutes.
sleep 10
ID="$(compose ps -q capture)"
[ -n "$ID" ] || fail "no capture container after compose up"
STATE="$(docker inspect -f '{{.State.Status}}' "$ID")"
[ "$STATE" = running ] || { compose logs --tail=50 capture; fail "capture is $STATE, not running"; }

# Written last, and only here. deploy/README.md tells an operator this file says
# what capture is actually running; a stamp written before the pull would say it
# about a deploy that failed at the pull.
printf '%s\n' "$FULL_SHA" > "$STATE_DIR/commit"

log "capture is running $WPBL_CAPTURE_IMAGE from $FULL_SHA"
log "watch it with: docker compose -p wpbl-capture logs -f"
log "the dead-man's switch confirms it within a few minutes (deploy/MONITORING.md)"
