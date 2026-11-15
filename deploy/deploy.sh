#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# deploy: put one commit of this repo on the droplet
#
# WHY THIS EXISTS
#   A deploy is two halves that must agree: the image built from a commit, and
#   the stack file and Caddyfile from that same commit. Running it from a
#   script in the repo means the whole procedure is reviewed, versioned, and
#   identical whether scripts/ship.sh ran it (ADR-0013) or a human did at 2am.
#   (Until 2026-11 GitHub Actions ran it, #42.)
#
#   It takes a commit, not an image. One argument names both halves, so there is
#   no way to deploy an image against someone else's stack file — and a rollback
#   is the same one action with an older commit.
#
# THE TOKEN COMES DOWN THE PIPE
#   Nothing on this box can log in to GHCR, deliberately: the repo is private,
#   so its package is too, and the only credential that works is an account-wide
#   classic PAT — which is not a thing to leave on an internet-facing machine.
#   Instead a caller may pipe in a short-lived token, we hold it for the length
#   of the pull, and log out on the way out whatever happens. CI did that until
#   2026-11; nothing does now (ADR-0013). See deploy/README.md.
#
#   With no token, the image has to be pullable with whatever credentials the
#   box happens to have (normally none) or already be in the local cache — which
#   is where scripts/ship.sh puts it (`docker save | ssh docker load`), the
#   normal state for a rollback to the previous deploy, and the whole reason
#   `docker image prune` is dangerous here.
#
# USAGE
#   ssh -n deploy@wpbl-stats-1 /opt/wpbl-stats/deploy/deploy.sh <commit-sha>
#   echo "$TOKEN" | ssh deploy@wpbl-stats-1 '... deploy.sh <commit-sha>'
#
#   -n matters when there is no token: without it ssh forwards your terminal as
#   the remote stdin, and the read below sits waiting on it.
# ---------------------------------------------------------------------------
set -euo pipefail

REGISTRY=ghcr.io
REGISTRY_USER=Kombuchelada
# Must match scripts/ship.sh's IMAGE_REPO and its `sha-` tag: ship.sh mints
# the tag and this reconstructs it, and there is no way to share the string
# across the SSH connection. Change one, change the other.
IMAGE_REPO="$REGISTRY/kombuchelada/wpbl-stats/web"
ENV_FILE=/etc/wpbl/wpbl.env
LOCKFILE=/tmp/wpbl-deploy.lock
HEALTH_TIMEOUT=240

log() { printf '[deploy %s] %s\n' "$(date -u +%H:%M:%SZ)" "$*"; }
fail() { printf '[deploy] ERROR: %s\n' "$*" >&2; exit 1; }

SHA="${1:-}"
[ -n "$SHA" ] || fail "usage: deploy.sh <commit-sha>"

REPO_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

# --- One at a time -----------------------------------------------------------
# Nothing else serialises two deploys started from different places — a ship.sh
# and a human by hand at the same moment — and two of these interleaving means
# one's `compose up` races the other's health wait, and the box can end up
# running the older image while both report success. -n rather than -w: whoever lost should be told, not
# queued behind a deploy they do not know about. The token on stdin passes
# through flock untouched.
if [ "${WPBL_DEPLOY_LOCKED:-0}" != "1" ]; then
    export WPBL_DEPLOY_LOCKED=1
    status=0
    flock -n -E 75 "$LOCKFILE" "$0" "$@" || status=$?
    if [ "$status" -eq 75 ]; then
        fail "another deploy is already running (holds $LOCKFILE)"
    fi
    exit "$status"
fi

# --- Half one: the working tree ---------------------------------------------
# The script that runs the deploy must be the deployed one, so the checkout
# happens first and then this re-execs itself from the new tree. Both the lock
# and stdin — the registry token — survive the exec, since exec keeps the file
# descriptors.
#
# --force discards anything modified on the box. That is the intent: this
# checkout is a deployment artifact, not somewhere to keep work. A hotfix edited
# in place here is gone at the next deploy either way; better it goes loudly at
# the start than silently at the end.
if [ "${WPBL_DEPLOY_REEXECED:-0}" != "1" ]; then
    cd "$REPO_DIR"
    log "fetching $SHA"
    git fetch --quiet origin main || fail "git fetch failed — is the deploy key still on this box?"
    git rev-parse --quiet --verify "$SHA^{commit}" >/dev/null \
        || fail "$SHA is not a commit in this repository"
    git checkout --quiet --force -B main "$SHA" || fail "could not check out $SHA"
    log "checkout is now $(git rev-parse --short HEAD)"

    export WPBL_DEPLOY_REEXECED=1
    exec "$REPO_DIR/deploy/deploy.sh" "$@"
fi

COMPOSE_FILE="$REPO_DIR/deploy/docker-compose.prod.yml"
[ -f "$COMPOSE_FILE" ] || fail "no stack file at $COMPOSE_FILE"
[ -r "$ENV_FILE" ] || fail "cannot read $ENV_FILE — is this user in the wpbl group?"

# The environment beats --env-file for ${...} substitution, so this is the image
# that ships even if the box's env file names another one. Which is the right way
# round — the deploy decides — but it means a stale WPBL_WEB_IMAGE in that file is
# silently dead rather than wrong, and someone will eventually edit it expecting
# an effect. Say so where they will see it.
if grep -qE '^[[:space:]]*WPBL_WEB_IMAGE=' "$ENV_FILE"; then
    log "note: $ENV_FILE sets WPBL_WEB_IMAGE; a deploy overrides it and it has no effect here"
fi

export WPBL_WEB_IMAGE="$IMAGE_REPO:sha-$SHA"
log "deploying $WPBL_WEB_IMAGE"

compose() {
    docker compose --env-file "$ENV_FILE" -f "$COMPOSE_FILE" "$@"
}

# --- Half two: the image -----------------------------------------------------
# read, not cat: a caller with nothing to send closes stdin and this returns
# empty immediately rather than blocking. The timeout is for the caller who
# forgets `ssh -n` and leaves a terminal on the other end.
TOKEN=""
if [ ! -t 0 ]; then
    read -r -t 10 TOKEN || true
fi

# Only web is pulled. `caddy:2-alpine` is a moving tag, so pulling it here would
# make every routine web deploy a coin-flip upgrade of the box's TLS terminator —
# the one container whose failure is the site being unreachable rather than
# broken. Caddy moves when someone decides it moves.
if [ -n "$TOKEN" ]; then
    # The logout is a trap rather than a line at the end because the failure that
    # matters is the pull failing: that is exactly when an untrapped script would
    # leave the token in ~/.docker/config.json until it expired.
    trap 'docker logout "$REGISTRY" >/dev/null 2>&1 || true' EXIT
    printf '%s' "$TOKEN" | docker login "$REGISTRY" -u "$REGISTRY_USER" --password-stdin >/dev/null \
        || fail "docker login to $REGISTRY failed"
    TOKEN=""
    log "pulling web"
    compose pull web || fail "pull of $WPBL_WEB_IMAGE failed"
elif compose pull web; then
    log "pulled with credentials already on the box"
elif docker image inspect "$WPBL_WEB_IMAGE" >/dev/null 2>&1; then
    log "cannot pull, but $WPBL_WEB_IMAGE is in the local cache; using that"
else
    fail "no registry token on stdin, and $WPBL_WEB_IMAGE can neither be pulled nor
       found in the local cache. This box cannot log in to GHCR by itself
       (deploy/README.md). From a machine with credentials:
         gh auth token | ssh deploy@wpbl-stats-1 'docker login ghcr.io -u $REGISTRY_USER --password-stdin'"
fi

# --- Bring it up -------------------------------------------------------------
# No --remove-orphans, ever. Capture runs outside this stack file precisely so a
# web deploy cannot touch it (ADR-0003), and --remove-orphans is the one flag
# that would reach out and stop it mid-game. No --build either: the image is the
# one built from the commit that passed the gate, and a build here would
# overwrite that tag with one that did not.
log "up"
compose up -d || fail "compose up failed"

# Caddy's config is a bind mount, so compose sees no change to the container when
# the Caddyfile changes and leaves it alone. Reload rather than restart: it swaps
# the config with no dropped connections, and it validates first, so a broken
# Caddyfile fails the deploy instead of taking the site's only door off its hinges.
#
# The stamp lives outside the checkout, which gets rewritten under it every
# deploy, and is written only once the reload has actually happened — recording a
# config as applied when it was not means it never gets applied at all.
STATE_DIR="$HOME/.wpbl-deploy"
mkdir -p "$STATE_DIR"
CADDY_STAMP="$STATE_DIR/Caddyfile.sha256"
CADDY_NOW="$(sha256sum "$REPO_DIR/deploy/Caddyfile" | cut -d' ' -f1)"
if [ "$CADDY_NOW" != "$(cat "$CADDY_STAMP" 2>/dev/null || true)" ]; then
    if [ -n "$(compose ps -q caddy)" ]; then
        log "Caddyfile changed; reloading caddy"
        compose exec -T caddy caddy reload --config /etc/caddy/Caddyfile \
            || fail "caddy rejected the new Caddyfile; the old config is still serving"
        printf '%s\n' "$CADDY_NOW" > "$CADDY_STAMP"
    else
        log "WARNING: the Caddyfile changed but no caddy container is running"
    fi
fi

# --- Did it actually come up? ------------------------------------------------
# `compose up` returns as soon as the container is started, which is not the same
# claim as "the site serves". Without this a deploy that crash-loops on a bad
# migration reports success and the operator finds out from a fan.
WEB_ID="$(compose ps -q web)"
[ -n "$WEB_ID" ] || fail "no web container after compose up"

log "waiting for web to be healthy (up to ${HEALTH_TIMEOUT}s)"
deadline=$((SECONDS + HEALTH_TIMEOUT))
while :; do
    state="$(docker inspect -f '{{.State.Status}}:{{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}' "$WEB_ID" 2>/dev/null || echo "gone:none")"
    case "$state" in
        running:healthy) log "web is healthy"; break ;;
        running:none) log "web has no healthcheck; treating running as up"; break ;;
    esac
    if [ "$SECONDS" -ge "$deadline" ]; then
        compose logs --tail=50 web || true
        fail "web did not become healthy within ${HEALTH_TIMEOUT}s (last state: $state).
       Roll back with: deploy/deploy.sh <previous-commit-sha>"
    fi
    sleep 5
done

# --- Sweep what deploys leave behind -----------------------------------------
# Every deploy pulls a new web image and keeps the old one — which is what makes
# a token-less rollback work, and also why the disk was filling at ~0.7 GiB/day
# (77 images on the box by 2026-08-15). Keep the image just deployed plus the
# two newest others, so a rollback stays a local operation, and delete the rest
# by tag. Never `docker image prune -a` here: it takes every rollback target
# with it. This runs only after the health gate, so a deploy that fails never
# sweeps the image it would roll back to.
#
# Sorting is by image build time, not pull time, so after a rollback the running
# image may not be the newest — hence the explicit exclusion of the one that was
# just deployed rather than trusting it to sort first.
log "sweeping old web images (keeping newest 3)"
docker image ls "$IMAGE_REPO" --format '{{.CreatedAt}}\t{{.Repository}}:{{.Tag}}' \
    | sort -r | cut -f2 \
    | grep -vFx "$WPBL_WEB_IMAGE" \
    | tail -n +3 \
    | while read -r old; do
        log "removing $old"
        docker image rmi "$old" >/dev/null || log "WARNING: could not remove $old"
    done

# Dangling images are pull leftovers nobody can roll back to, and the build
# cache is dead weight by design — nothing builds on this box (no --build,
# ever). Neither failing is worth failing a deploy that already serves.
docker image prune -f >/dev/null 2>&1 || true
docker builder prune -af >/dev/null 2>&1 || true

log "deployed $WPBL_WEB_IMAGE at $(git -C "$REPO_DIR" rev-parse --short HEAD)"
