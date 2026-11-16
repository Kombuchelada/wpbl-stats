#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# homelab-runner: take this repo's old self-hosted GitHub runners off Homelab
#
# WHY THIS EXISTS
#   Until 2026-11 the tests ran on GitHub Actions, preferring two self-hosted
#   runners on Homelab (`homelab`, `homelab-2`) and falling back to a hosted
#   one (#51). CI left GitHub (ADR-0013, #243): the gate is scripts/check.sh,
#   run locally, and nothing on GitHub executes anything. The runners are dead
#   weight — a `github-runner` user in the docker group, two systemd services,
#   and two registrations — and this script is what removes them. It used to
#   install them too; that half is gone with the workflows it served, and is in
#   git history before ADR-0013 if anyone ever wants it back.
#
# WHERE IT RUNS
#   On Homelab, as **you** — not under sudo. It elevates for the parts that
#   need it and will prompt. Run the whole thing as root and the GitHub half
#   fails instead: a removal token comes from your `gh` login, and root's `gh`
#   is a different, unauthenticated one.
#
# WHAT `remove` TAKES DOWN
#   For every instance anything still knows about — a directory under
#   /opt/actions-runner*, an `actions.runner.<repo>.*` unit, or a registration
#   on GitHub, unioned, because any one can outlive the other two: the service
#   (stopped, disabled, unit file deleted), the registration on both sides, and
#   the directory. Then the shared `github-runner` user. Every step is
#   best-effort and safe to repeat; a registration already deleted on GitHub
#   is simply not found.
#
# USAGE
#   ./scripts/homelab-runner.sh remove      # stop, uninstall and deregister all
#   ./scripts/homelab-runner.sh status      # what systemd and GitHub each think
# ---------------------------------------------------------------------------
set -euo pipefail

REPO="${WPBL_RUNNER_REPO:-Kombuchelada/wpbl-stats}"
RUNNER_USER="${WPBL_RUNNER_USER:-github-runner}"
RUNNER_HOME="${WPBL_RUNNER_HOME:-/opt/actions-runner}"
RUNNER_NAME="${WPBL_RUNNER_NAME:-homelab}"

# Instance 1 was the historical single runner, name and directory unsuffixed;
# every later one is suffixed.
instance_name() { [ "$1" -eq 1 ] && echo "$RUNNER_NAME" || echo "$RUNNER_NAME-$1"; }
instance_home() { [ "$1" -eq 1 ] && echo "$RUNNER_HOME" || echo "$RUNNER_HOME-$1"; }

fail() { echo "homelab-runner: $*" >&2; exit 1; }
note() { echo "homelab-runner: $*"; }

need() { command -v "$1" >/dev/null 2>&1 || fail "$1 is not installed"; }

# A *removal* token — `config.sh remove` rejects a registration token. It lives
# ~1 hour and is single-use, so each instance fetches its own.
removal_token() {
    gh api --method POST "repos/$REPO/actions/runners/remove-token" --jq .token \
        || fail "could not get a removal token — is 'gh auth status' happy, and does the login administer $REPO?"
}

# Stop one instance's service and hand its registration back. Both halves are
# best-effort: a runner that cannot be unregistered locally is still
# deregistered by id afterwards.
tear_down_local() {
    local home="$1"
    if sudo test -x "$home/svc.sh"; then
        sudo bash -c "cd '$home' && ./svc.sh stop && ./svc.sh uninstall" || true
    fi
    if sudo test -f "$home/.runner"; then
        sudo -u "$RUNNER_USER" env HOME="$home" \
            "$home/config.sh" remove --token "$(removal_token)" || true
    fi
}

# The runner's own id on GitHub's side, or empty when GitHub has never heard of
# it (or it was deleted there already).
runner_id() {
    gh api "repos/$REPO/actions/runners" \
        --jq ".runners[] | select(.name == \"$1\") | .id" 2>/dev/null || true
}

# The unit-name prefix `svc.sh` builds, which is how a unit is traced back to
# this repo's runners and not to some other repo's on the same box.
UNIT_PREFIX="actions.runner.${REPO//\//-}."

# Everything one instance leaves anywhere: the unit, the registration on both
# sides, the directory. Not the user — that is shared, and goes last.
destroy_instance() {
    local n="$1" name home unit id
    name=$(instance_name "$n")
    home=$(instance_home "$n")

    tear_down_local "$home"

    # `svc.sh uninstall` is best-effort and the directory is about to go, so a
    # uninstall that quietly failed would leave the unit enabled, pointing at
    # nothing, and failing on every boot from now on. `|| true` because
    # list-unit-files exits 1 when nothing matches — the usual case once svc.sh
    # did its job — and under pipefail that silently ended `remove` right here,
    # after instance 1's service and before its directory, the second instance
    # and the user (2026-11-16).
    unit=$(systemctl list-unit-files --no-legend "$UNIT_PREFIX$name.service" | awk '{print $1}' || true)
    if [ -n "$unit" ]; then
        note "clearing leftover unit $unit"
        sudo systemctl disable --now "$unit" || true
        sudo rm -f "/etc/systemd/system/$unit"
        sudo systemctl daemon-reload
    fi

    id=$(runner_id "$name")
    if [ -n "$id" ]; then
        note "deregistering runner $id ($name)"
        gh api --method DELETE "repos/$REPO/actions/runners/$id" || true
    fi

    sudo rm -rf "$home"
}

# Instance numbers anything on this box or on GitHub still knows about — the
# directories, the units, and the registrations, unioned.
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

remove_runner() {
    need gh
    [ "$(id -u)" -ne 0 ] || fail "run this as yourself, not as root — it needs your gh login"

    local n
    for n in $(known_instances); do
        destroy_instance "$n"
    done

    # Anything of this repo's still wearing a unit under a name known_instances
    # cannot recognise. Scoped to this repo by the prefix `svc.sh` builds,
    # because another repo's runner may share the box.
    local unit
    for unit in $(systemctl list-unit-files --no-legend "$UNIT_PREFIX*.service" 2>/dev/null | awk '{print $1}'); do
        note "clearing leftover unit $unit"
        sudo systemctl disable --now "$unit" || true
        sudo rm -f "/etc/systemd/system/$unit"
        sudo systemctl daemon-reload
    done

    sudo userdel "$RUNNER_USER" 2>/dev/null || true
    note "removed. Nothing of the self-hosted runners is left on this box or on GitHub."
}

status_runner() {
    need gh
    local found
    found=$(for n in $(known_instances); do instance_name "$n"; done | paste -sd' ')
    note "instances this box or GitHub knows about: ${found:-none}"
    systemctl --no-pager --plain list-units 'actions.runner.*' || true
    gh api "repos/$REPO/actions/runners" \
        --jq '.runners[] | "\(.name)\t\(.status)\t[\([.labels[].name] | join(","))]"' \
        || note "could not read GitHub's runner list"
}

case "${1:-}" in
    remove) remove_runner ;;
    status) status_runner ;;
    *)      fail "usage: $0 remove|status (installing went with GitHub CI; see ADR-0013)" ;;
esac
