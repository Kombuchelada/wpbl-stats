#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# setup-hooks: point git at the tracked hooks in .githooks/
#
# WHY THIS EXISTS
#   Git never runs hooks it fetched, so the pre-push gate in .githooks/ does
#   nothing in a clone until someone says so (ADR-0013, #243). This says so:
#   `git config core.hooksPath .githooks`. The setting lives in the clone's
#   shared config, so one run covers every worktree of it. The path is
#   relative, so each worktree runs the hooks of the commit it has checked out.
#
# USAGE
#   scripts/setup-hooks.sh     once per clone; safe to run again
# ---------------------------------------------------------------------------
set -euo pipefail

cd "$(git rev-parse --show-toplevel)"

current="$(git config --get core.hooksPath || true)"
if [ "$current" = .githooks ]; then
    echo "core.hooksPath is already .githooks; nothing to do"
else
    git config core.hooksPath .githooks
    echo "set core.hooksPath to .githooks (was ${current:-unset}); the pre-push gate on main is on"
fi
