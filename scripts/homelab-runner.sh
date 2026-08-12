#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# homelab-runner: install, replace or remove this repo's self-hosted CI runners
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
#   - A systemd service per runner, started and enabled, so the runners come
#     back with the machine.
#
# WHY MORE THAN ONE OF THEM
#   A runner service executes one job at a time. `test` and `reconcile-archive`
#   depend on nothing but `pick` and both land here, so with a single listener
#   the second one waits out the first for no reason: on run 31636823599,
#   ~26s of a ~218s run (#91). Two listeners let them overlap. They share the
#   Docker daemon, which is what `test` uses through Testcontainers — it asks
#   for random host ports and its containers are named per run, so two jobs
#   using it at once is the same arrangement as two of them running on one
#   developer's machine. Each instance keeps its own work directory and its own
#   tool cache; the second one therefore pays for its own .NET SDK download,
#   once. What they do share is `$HOME` — every instance runs as the same user,
#   whose home is instance 1's directory — so the NuGet package cache under it
#   is common to both. That is a saving rather than a hazard: restore takes a
#   lock on that directory precisely because concurrent restores are ordinary.
#
#   WPBL_RUNNER_COUNT sets how many. Instance 1 keeps the plain `homelab` name
#   and `/opt/actions-runner` so an install over an existing single runner
#   upgrades it in place rather than orphaning it; the rest are `homelab-2`,
#   `homelab-3`, … in sibling directories. Lowering the count and installing
#   again takes the extras down.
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
#   ./scripts/homelab-runner.sh install     # first time, to upgrade, and to
#                                           #   change WPBL_RUNNER_COUNT
#   ./scripts/homelab-runner.sh remove      # deregister and delete everything
#   ./scripts/homelab-runner.sh status      # what systemd and GitHub each think
#
#   WPBL_RUNNER_COUNT=1 ./scripts/homelab-runner.sh install   # back to one
# ---------------------------------------------------------------------------
set -euo pipefail

REPO="${WPBL_RUNNER_REPO:-Kombuchelada/wpbl-stats}"
RUNNER_USER="${WPBL_RUNNER_USER:-github-runner}"
RUNNER_HOME="${WPBL_RUNNER_HOME:-/opt/actions-runner}"
RUNNER_NAME="${WPBL_RUNNER_NAME:-homelab}"
RUNNER_LABELS="${WPBL_RUNNER_LABELS:-homelab}"
RUNNER_VERSION="${WPBL_RUNNER_VERSION:-2.336.0}"
RUNNER_COUNT="${WPBL_RUNNER_COUNT:-2}"

# Instance 1 is the historical single runner, name and directory unchanged;
# every later one is suffixed. Two functions rather than an array so the naming
# rule is stated once and `remove` can ask about instances `install` never made.
instance_name() { [ "$1" -eq 1 ] && echo "$RUNNER_NAME" || echo "$RUNNER_NAME-$1"; }
instance_home() { [ "$1" -eq 1 ] && echo "$RUNNER_HOME" || echo "$RUNNER_HOME-$1"; }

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

# Stop one instance's service and hand its registration back, leaving its
# directory on disk but unconfigured. Both halves are best-effort: this runs on the paths where
# something is already wrong, and a runner that cannot be unregistered locally
# is still deregistered by id afterwards.
#
# It exists because `config.sh --replace` does not do it. That flag settles a
# name collision on GitHub's side; the local check is separate and refuses
# outright when `.runner` is already there — so without this, a second
# `install` extracts new binaries under a running listener and then aborts.
tear_down_local() {
    local home="$1"
    if sudo test -x "$home/svc.sh"; then
        sudo bash -c "cd '$home' && ./svc.sh stop && ./svc.sh uninstall" || true
    fi
    if sudo test -f "$home/.runner"; then
        # A fresh removal token per instance: they are single-use, so one
        # fetched for the first would be rejected by the second.
        sudo -u "$RUNNER_USER" env HOME="$home" \
            "$home/config.sh" remove --token "$(removal_token)" || true
    fi
}

# The runner's own id on GitHub's side, or empty when GitHub has never heard of
# it. Deregistering by id is what makes 'remove' work even when the local
# config is already gone.
runner_id() {
    gh api "repos/$REPO/actions/runners" \
        --jq ".runners[] | select(.name == \"$1\") | .id" 2>/dev/null || true
}

# Everything one instance leaves anywhere: the unit, the registration on both
# sides, the directory. Not the user — that is shared, and goes last in
# `remove`.
destroy_instance() {
    local n="$1" name home unit
    name=$(instance_name "$n")
    home=$(instance_home "$n")

    tear_down_local "$home"

    # The unit is the one thing here that outlives its own directory. `svc.sh
    # uninstall` is best-effort, and the directory is about to go — so a
    # uninstall that quietly failed would leave `actions.runner.*.service`
    # enabled, pointing at nothing, and failing on every boot from now on.
    # Matched by this instance's runner name, so taking one down leaves the
    # others listening.
    unit=$(systemctl list-unit-files --no-legend "$UNIT_PREFIX$name.service" | awk '{print $1}')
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
    id=$(runner_id "$name")
    if [ -n "$id" ]; then
        note "deregistering runner $id ($name)"
        gh api --method DELETE "repos/$REPO/actions/runners/$id" || true
    fi

    sudo rm -rf "$home"
}

# The unit-name prefix `svc.sh` builds, which is how a unit is traced back to
# this repo's runners and not to some other repo's on the same box.
UNIT_PREFIX="actions.runner.${REPO//\//-}."

# Instance numbers anything on this box or on GitHub still knows about — the
# directories, the units, and the registrations, unioned, because any one of
# the three can outlive the other two. What makes `remove` complete and a
# lowered WPBL_RUNNER_COUNT actually shrink, rather than leaving a listener
# nothing will ever take down.
#
# systemd is in here for the case the other two miss: a directory deleted by
# hand and a registration deleted in GitHub's UI leave an enabled unit pointing
# at nothing, which fails on every boot from then on and which nothing else
# here would ever look for.
known_instances() {
    {
        for d in "$RUNNER_HOME" "$RUNNER_HOME"-*; do
            [ -e "$d" ] || continue
            [ "$d" = "$RUNNER_HOME" ] && echo 1 || echo "${d##*-}"
        done
        systemctl list-unit-files --no-legend "$UNIT_PREFIX*.service" 2>/dev/null | awk '{print $1}' \
            | sed -n -e "s/^$UNIT_PREFIX$RUNNER_NAME\.service\$/1/p" \
                     -e "s/^$UNIT_PREFIX$RUNNER_NAME-\([0-9][0-9]*\)\.service\$/\1/p"
        gh api "repos/$REPO/actions/runners" --jq '.runners[].name' 2>/dev/null \
            | sed -n -e "s/^$RUNNER_NAME\$/1/p" -e "s/^$RUNNER_NAME-\([0-9][0-9]*\)\$/\1/p"
    } | grep -E '^[0-9]+$' | sort -n -u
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

    [ "$RUNNER_COUNT" -ge 1 ] 2>/dev/null \
        || fail "WPBL_RUNNER_COUNT must be a positive integer, not '$RUNNER_COUNT'"

    # Before the sudo prompt, so a login problem is a message rather than a
    # half-made user. It is also the token instance 1 registers with — each
    # `config.sh` run consumes the token it is given, so every instance after
    # the first fetches its own inside the loop.
    local token
    token=$(registration_token)

    if ! id -u "$RUNNER_USER" >/dev/null 2>&1; then
        note "creating $RUNNER_USER"
        sudo useradd --system --create-home --home-dir "$RUNNER_HOME" --shell /usr/sbin/nologin "$RUNNER_USER"
    fi
    sudo usermod -aG docker "$RUNNER_USER"

    # Lowering the count is an install, not a `remove`: whatever anything still
    # knows about above the new count comes down, or it keeps listening with
    # nothing left to maintain it. *Before* the install loop, which takes
    # minutes: a surplus listener left running through it can pick up a job and
    # then have `svc.sh stop` pulled out from under it halfway.
    local extra
    for extra in $(known_instances); do
        if [ "$extra" -gt "$RUNNER_COUNT" ]; then
            note "taking down instance $extra, which is above WPBL_RUNNER_COUNT=$RUNNER_COUNT"
            destroy_instance "$extra"
        fi
    done

    local n
    for n in $(seq 1 "$RUNNER_COUNT"); do
        install_instance "$n" "$token"
        # An `if`, not a `&&`: a false `&&` at the end of a loop body is a
        # nonzero status under `set -e`, and would end the install silently
        # after the last instance.
        if [ "$n" -lt "$RUNNER_COUNT" ]; then
            token=$(registration_token)
        fi
    done

    note "installed $RUNNER_COUNT runner(s). CI will pick Homelab on the next push, once RUNNER_PROBE_TOKEN exists."
}

# One instance: directory, binaries, registration, service. Everything shared
# between instances — the user, the docker group, jq, the archive check — is
# done once by the caller.
install_instance() {
    local n="$1" token="$2" name home
    name=$(instance_name "$n")
    home=$(instance_home "$n")

    # An install onto an install is the upgrade path, and it starts by taking
    # that instance down — never by unpacking a new runner underneath a listener
    # that is running out of those files. Only this instance: the others are
    # left listening until their own turn comes round.
    if sudo test -e "$home/.runner"; then
        note "an existing runner is installed at $home; taking it down first"
        tear_down_local "$home"
    fi

    sudo install -d -o "$RUNNER_USER" -g "$RUNNER_USER" -m 0750 "$home"

    if [ "$(sudo cat "$home/.version" 2>/dev/null)" != "$RUNNER_VERSION" ]; then
        note "fetching runner $RUNNER_VERSION into $home"
        local tarball
        tarball=$(mktemp -t actions-runner-XXXXXX.tar.gz)
        curl -fsSL -o "$tarball" \
            "https://github.com/actions/runner/releases/download/v$RUNNER_VERSION/actions-runner-linux-x64-$RUNNER_VERSION.tar.gz"
        sudo tar -xzf "$tarball" -C "$home"
        rm -f "$tarball"
        # libicu and friends. The runner ships the check as a script because the
        # failure without them is a .NET stack trace, not a missing package.
        #
        # From inside the instance directory: it resolves `./bin/...` relative to
        # the working directory, so run it anywhere else and its verification step
        # reports every runtime library as missing while installing nothing.
        # Its output is held back and shown only on failure — on a current
        # Ubuntu it walks a list of libicu versions and prints `E: Unable to
        # locate package` for the ones that do not exist there, which is what
        # success looks like and reads like a wall of errors.
        #
        # It installs packages, so the second instance's run is a no-op that
        # takes a second. Cheaper than teaching this to skip it and being wrong
        # about which libraries a future runner version wants.
        local log
        log=$(mktemp -t installdependencies-XXXXXX.log)
        if ! sudo bash -c "cd '$home' && ./bin/installdependencies.sh" > "$log" 2>&1; then
            cat "$log" >&2
            fail "the runner's dependency install failed — see above"
        fi
        rm -f "$log"
        echo "$RUNNER_VERSION" | sudo tee "$home/.version" >/dev/null
        sudo chown -R "$RUNNER_USER:$RUNNER_USER" "$home"
    fi

    # --replace so a reinstall takes the existing registration over rather than
    # leaving an offline ghost behind — an offline runner with the `homelab`
    # label is invisible to CI's probe, but it is one more thing to explain.
    #
    # Same labels on every instance, deliberately: CI asks whether *any* online
    # runner carries `homelab` and then sends jobs to that label, so a second
    # one only adds capacity if it is indistinguishable from the first. What
    # keeps them apart is the name, which is what the unit is named after.
    note "registering as $name [$RUNNER_LABELS]"
    sudo -u "$RUNNER_USER" env HOME="$home" "$home/config.sh" \
        --unattended --replace \
        --url "https://github.com/$REPO" \
        --token "$token" \
        --name "$name" \
        --labels "$RUNNER_LABELS" \
        --work _work

    note "installing the service for $name"
    sudo bash -c "cd '$home' && ./svc.sh install '$RUNNER_USER' && ./svc.sh start"
}

remove_runner() {
    need gh
    [ "$(id -u)" -ne 0 ] || fail "run this as yourself, not as root — it needs your gh login"

    # Every instance anything still knows about, not just the ones the current
    # WPBL_RUNNER_COUNT would make: `remove` means nothing of this is left
    # behind, whatever the count was when it was installed.
    local n
    for n in $(known_instances); do
        destroy_instance "$n"
    done

    # And then anything of this repo's still wearing a unit — an instance
    # installed under a different WPBL_RUNNER_NAME has a name `known_instances`
    # cannot recognise, and a unit left enabled over a directory that is gone
    # fails on every boot from now on. Scoped to this repo by the prefix
    # `svc.sh` builds, because another repo's runner may share the box.
    local unit
    for unit in $(systemctl list-unit-files --no-legend "$UNIT_PREFIX*.service" 2>/dev/null | awk '{print $1}'); do
        note "clearing leftover unit $unit"
        sudo systemctl disable --now "$unit" || true
        sudo rm -f "/etc/systemd/system/$unit"
        sudo systemctl daemon-reload
    done

    # The user is shared, so it goes last and only once. `userdel` on a user
    # with no instances left to own is the end of the whole arrangement.
    sudo userdel "$RUNNER_USER" 2>/dev/null || true
    note "removed. CI falls back to ubuntu-latest from the next push."
}

status_runner() {
    need gh
    # What is installed, not what this shell's WPBL_RUNNER_COUNT would install:
    # a box deliberately running one would otherwise be reported as half broken
    # by anyone who ran `status` without setting the variable.
    local found
    found=$(for n in $(known_instances); do instance_name "$n"; done | paste -sd' ')
    note "instances this box or GitHub knows about: ${found:-none}"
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
