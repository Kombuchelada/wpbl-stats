#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# homelab-runner: install, replace or remove this repo's self-hosted CI runner
#
# WHY THIS EXISTS
#   CI prefers Homelab and falls back to a GitHub-hosted runner
#   (.github/workflows/ci.yml, issue #51). The fallback is what makes the
#   arrangement safe; this script is what makes the preferred path exist. Two
#   things justify it, and neither is money — Actions minutes for this repo run
#   at a few percent of the free allowance:
#     - The reconciliation suite can run against the *whole* archive, because
#       Homelab holds the nightly mirror of the bucket on local disk (#18). A
#       hosted runner sees the committed fixtures and nothing else.
#     - Speed, from warm NuGet and Docker caches and 32 cores.
#
# WHERE IT RUNS
#   On Homelab, as **you** — not under sudo. It elevates for the parts that
#   need it and will prompt. Run the whole thing as root and the GitHub half
#   fails instead: a registration token comes from your `gh` login, and root's
#   `gh` is a different, unauthenticated one.
#
# WHAT IT CREATES
#   - A dedicated unprivileged user, `github-runner`, whose home is the runner
#     directory. Not your own account: this user executes whatever a push to
#     this repo says to execute, and your home is an encrypted mount that only
#     exists while you are logged in — a service living there would die at
#     logout and take CI with it.
#   - That user in the `docker` group, which the seam-1 tests need
#     (Testcontainers) and which is, honestly, root on this box by another name.
#     It is the same grant the tests already have when you run them yourself.
#   - A systemd service, started and enabled, so the runner comes back with the
#     machine.
#
# WHAT IT DELIBERATELY DOES NOT DO
#   - **No sudo for the runner user.** The deploy job's tailnet work reads the
#     world-readable tailscaled socket instead.
#   - **No CPUQuota.** Homelab is for running the suite wide and fast; the
#     few-core coverage that catches harness races lives in the scheduled
#     hosted canary (.github/workflows/canary.yml), which is where it belongs
#     now that it has to be deliberate.
#
# USAGE
#   ./scripts/homelab-runner.sh install     # first time, and to upgrade
#   ./scripts/homelab-runner.sh remove      # deregister and delete everything
#   ./scripts/homelab-runner.sh status      # what systemd and GitHub each think
# ---------------------------------------------------------------------------
set -euo pipefail

REPO="${WPBL_RUNNER_REPO:-Kombuchelada/wpbl-stats}"
RUNNER_USER="${WPBL_RUNNER_USER:-github-runner}"
RUNNER_HOME="${WPBL_RUNNER_HOME:-/opt/actions-runner}"
RUNNER_NAME="${WPBL_RUNNER_NAME:-homelab}"
RUNNER_LABELS="${WPBL_RUNNER_LABELS:-homelab}"
RUNNER_VERSION="${WPBL_RUNNER_VERSION:-2.336.0}"

# The archive the reconcile-archive job reads. Named here only to be checked:
# the job fails loudly on a missing archive rather than quietly testing the
# fixtures, and finding that out at install time is cheaper than in CI.
ARCHIVE_DIR="${WPBL_ARCHIVE_DIR:-$WPBL_DATA_ROOT/backups/wpbl-archive/archive}"

fail() { echo "homelab-runner: $*" >&2; exit 1; }
note() { echo "homelab-runner: $*"; }

need() { command -v "$1" >/dev/null 2>&1 || fail "$1 is not installed"; }

# A registration token, fetched as the human running this. It lives ~1 hour and
# is single-use, which is why it is never stored anywhere: every install and
# every removal fetches its own.
registration_token() {
    gh api --method POST "repos/$REPO/actions/runners/registration-token" --jq .token \
        || fail "could not get a registration token — is 'gh auth status' happy, and does the login administer $REPO?"
}

# A *removal* token, which is a different endpoint and a different token from
# the registration one — `config.sh remove` rejects a registration token.
removal_token() {
    gh api --method POST "repos/$REPO/actions/runners/remove-token" --jq .token \
        || fail "could not get a removal token — is 'gh auth status' happy, and does the login administer $REPO?"
}

# Stop the service and hand the registration back, leaving RUNNER_HOME on disk
# but unconfigured. Both halves are best-effort: this runs on the paths where
# something is already wrong, and a runner that cannot be unregistered locally
# is still deregistered by id afterwards.
#
# It exists because `config.sh --replace` does not do it. That flag settles a
# name collision on GitHub's side; the local check is separate and refuses
# outright when `.runner` is already there — so without this, a second
# `install` extracts new binaries under a running listener and then aborts.
tear_down_local() {
    if sudo test -x "$RUNNER_HOME/svc.sh"; then
        sudo bash -c "cd '$RUNNER_HOME' && ./svc.sh stop && ./svc.sh uninstall" || true
    fi
    if sudo test -f "$RUNNER_HOME/.runner"; then
        sudo -u "$RUNNER_USER" env HOME="$RUNNER_HOME" \
            "$RUNNER_HOME/config.sh" remove --token "$(removal_token)" || true
    fi
}

# The runner's own id on GitHub's side, or empty when GitHub has never heard of
# it. Deregistering by id is what makes 'remove' work even when the local
# config is already gone.
runner_id() {
    gh api "repos/$REPO/actions/runners" \
        --jq ".runners[] | select(.name == \"$RUNNER_NAME\") | .id" 2>/dev/null || true
}

install_runner() {
    need gh
    need curl
    need docker
    [ "$(id -u)" -ne 0 ] || fail "run this as yourself, not as root — it needs your gh login (see the header)"

    # The deploy job reads the tailnet peer list through jq, which a hosted
    # runner has preinstalled and a laptop very often does not. Finding that out
    # here beats finding it out in a deploy.
    if ! command -v jq >/dev/null 2>&1; then
        note "installing jq, which the deploy job needs"
        sudo apt-get install -y jq
    fi

    [ -d "$ARCHIVE_DIR/rest/boxscore" ] \
        || fail "$ARCHIVE_DIR/rest/boxscore does not exist — is the disk holding the archive mounted? (scripts/archive-pull.sh)"

    # Before the sudo prompt, so a login problem is a message rather than a
    # half-made user.
    local token
    token=$(registration_token)

    # An install onto an install is the upgrade path, and it starts by taking
    # the old one down — never by unpacking a new runner underneath a listener
    # that is running out of those files.
    if sudo test -e "$RUNNER_HOME/.runner"; then
        note "an existing runner is installed here; taking it down first"
        tear_down_local
    fi

    if ! id -u "$RUNNER_USER" >/dev/null 2>&1; then
        note "creating $RUNNER_USER"
        sudo useradd --system --create-home --home-dir "$RUNNER_HOME" --shell /usr/sbin/nologin "$RUNNER_USER"
    fi
    sudo usermod -aG docker "$RUNNER_USER"
    sudo install -d -o "$RUNNER_USER" -g "$RUNNER_USER" -m 0750 "$RUNNER_HOME"

    if [ "$(sudo cat "$RUNNER_HOME/.version" 2>/dev/null)" != "$RUNNER_VERSION" ]; then
        note "fetching runner $RUNNER_VERSION"
        local tarball
        tarball=$(mktemp -t actions-runner-XXXXXX.tar.gz)
        curl -fsSL -o "$tarball" \
            "https://github.com/actions/runner/releases/download/v$RUNNER_VERSION/actions-runner-linux-x64-$RUNNER_VERSION.tar.gz"
        sudo tar -xzf "$tarball" -C "$RUNNER_HOME"
        rm -f "$tarball"
        # libicu and friends. The runner ships the check as a script because the
        # failure without them is a .NET stack trace, not a missing package.
        #
        # From inside RUNNER_HOME: it resolves `./bin/...` relative to the
        # working directory, so run it anywhere else and its verification step
        # reports every runtime library as missing while installing nothing.
        # Its output is held back and shown only on failure — on a current
        # Ubuntu it walks a list of libicu versions and prints `E: Unable to
        # locate package` for the ones that do not exist there, which is what
        # success looks like and reads like a wall of errors.
        local log
        log=$(mktemp -t installdependencies-XXXXXX.log)
        if ! sudo bash -c "cd '$RUNNER_HOME' && ./bin/installdependencies.sh" > "$log" 2>&1; then
            cat "$log" >&2
            fail "the runner's dependency install failed — see above"
        fi
        rm -f "$log"
        echo "$RUNNER_VERSION" | sudo tee "$RUNNER_HOME/.version" >/dev/null
        sudo chown -R "$RUNNER_USER:$RUNNER_USER" "$RUNNER_HOME"
    fi

    # --replace so a reinstall takes the existing registration over rather than
    # leaving an offline ghost behind — an offline runner with the `homelab`
    # label is invisible to CI's probe, but it is one more thing to explain.
    note "registering as $RUNNER_NAME [$RUNNER_LABELS]"
    sudo -u "$RUNNER_USER" env HOME="$RUNNER_HOME" "$RUNNER_HOME/config.sh" \
        --unattended --replace \
        --url "https://github.com/$REPO" \
        --token "$token" \
        --name "$RUNNER_NAME" \
        --labels "$RUNNER_LABELS" \
        --work _work

    note "installing the service"
    sudo bash -c "cd '$RUNNER_HOME' && ./svc.sh install '$RUNNER_USER' && ./svc.sh start"

    note "installed. CI will pick Homelab on the next push, once RUNNER_PROBE_TOKEN exists."
}

remove_runner() {
    need gh
    [ "$(id -u)" -ne 0 ] || fail "run this as yourself, not as root — it needs your gh login"

    tear_down_local

    # The unit is the one thing here that outlives its own directory. `svc.sh
    # uninstall` is best-effort, and the two lines after this delete the
    # directory and the user it runs as — so a uninstall that quietly failed
    # would leave `actions.runner.*.service` enabled, pointing at nothing, and
    # failing on every boot from now on. Cheap to make certain.
    local unit
    unit=$(systemctl list-unit-files --no-legend 'actions.runner.*' | awk '{print $1}')
    if [ -n "$unit" ]; then
        note "clearing leftover unit $unit"
        sudo systemctl disable --now "$unit" || true
        sudo rm -f "/etc/systemd/system/$unit"
        sudo systemctl daemon-reload
    fi

    # Whatever the local half managed, GitHub's half must end up clean: a
    # registration nobody can reach still shows in the runners list, and CI's
    # probe only looks at `status`, so a stale *online* one would be worse.
    local id
    id=$(runner_id)
    if [ -n "$id" ]; then
        note "deregistering runner $id"
        gh api --method DELETE "repos/$REPO/actions/runners/$id" || true
    fi

    sudo rm -rf "$RUNNER_HOME"
    sudo userdel "$RUNNER_USER" 2>/dev/null || true
    note "removed. CI falls back to ubuntu-latest from the next push."
}

status_runner() {
    need gh
    systemctl --no-pager --plain list-units 'actions.runner.*' || true
    gh api "repos/$REPO/actions/runners" \
        --jq '.runners[] | "\(.name)\t\(.status)\t[\([.labels[].name] | join(","))]"' \
        || note "could not read GitHub's runner list"
}

case "${1:-}" in
    install) install_runner ;;
    remove)  remove_runner ;;
    status)  status_runner ;;
    *)       fail "usage: $0 install|remove|status" ;;
esac
