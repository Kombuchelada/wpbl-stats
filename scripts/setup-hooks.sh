#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# setup-hooks: put the pre-push gate in front of every push from this clone
#
# WHY THIS EXISTS
#   Git never runs hooks it fetched, so the pre-push gate in .githooks/ does
#   nothing in a clone until someone says so (ADR-0013, #243). This says so, by
#   writing a small dispatcher into the clone's own hooks directory (the one
#   every worktree shares): on each push it runs the checked-out tree's
#   .githooks/pre-push, so a worktree runs the gate of the commit it has out.
#
# WHY NOT core.hooksPath
#   `git config core.hooksPath .githooks` was the first version, and it does not
#   survive this machine. Claude Code rewrites a relative core.hooksPath in the
#   shared config to an absolute one every time it creates an agent worktree
#   (seen 2026-11-15: `.githooks` became
#   `~/wpbl-stats/.githooks`), which points every worktree at
#   the main checkout's tree. That checkout is often on a branch from before the
#   gate, so git found no hook there and every push to main went through
#   unchecked, silently. So this unsets core.hooksPath, which leaves git on
#   <common dir>/hooks, a place nothing rewrites.
#
# A CHECKOUT FROM BEFORE THE GATE
#   has no .githooks/pre-push to dispatch to. The dispatcher then refuses a push
#   to main itself rather than waving it through: it cannot judge the commit, and
#   scripts/merge.sh can (it pushes from a fresh worktree of the merged tree).
#   Pushes to every other ref go through, as they do with the gate.
#
# USAGE
#   scripts/setup-hooks.sh     once per clone; safe to run again
# ---------------------------------------------------------------------------
set -euo pipefail

cd "$(git rev-parse --show-toplevel)"

hooks="$(git rev-parse --path-format=absolute --git-common-dir)/hooks"
target="$hooks/pre-push"

current="$(git config --get core.hooksPath || true)"
if [ -n "$current" ]; then
    git config --unset-all core.hooksPath
    echo "unset core.hooksPath (was $current); git now runs the hooks in $hooks"
fi

dispatcher="$(cat <<'HOOK'
#!/usr/bin/env bash
# Written by scripts/setup-hooks.sh (#243); edit that, not this.
# Runs the checked-out tree's .githooks/pre-push. A tree without one predates
# the local gate, so a push to main from it is refused rather than unchecked.
tracked="$(git rev-parse --show-toplevel)/.githooks/pre-push"
[ -x "$tracked" ] && exec "$tracked" "$@"
while read -r _ _ remote_ref _; do
    if [ "$remote_ref" = refs/heads/main ]; then
        echo "pre-push: this checkout has no .githooks/pre-push (it predates the local gate, #243), so nothing here can judge a push to main. Land it with scripts/merge.sh." >&2
        exit 1
    fi
done
exit 0
HOOK
)"

mkdir -p "$hooks"
if [ -f "$target" ] && [ "$(cat "$target")" = "$dispatcher" ]; then
    echo "the pre-push dispatcher in $hooks is already current; nothing to do"
else
    [ ! -e "$target" ] || cp "$target" "$target.before-setup-hooks"
    printf '%s\n' "$dispatcher" > "$target"
    echo "wrote the pre-push dispatcher to $target; the gate on main is on"
fi
chmod +x "$target"
