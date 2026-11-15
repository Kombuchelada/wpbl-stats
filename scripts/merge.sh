#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# merge: land pull requests on main here, each merge commit gated by check.sh
#
# WHY THIS EXISTS
#   It is the only way onto main (ADR-0013, #243). GitHub cannot protect a
#   branch on this plan, so the gate has to run where the merge happens, and
#   that means the merge happens here: locally, in GitHub's own merge-commit
#   shape, with scripts/check.sh run on every merge commit before anything is
#   pushed. GitHub marks a pull request merged when its head commit lands in
#   its base, so a plain push is all it needs to see.
#
#   `gh pr merge` (and the Merge button) still work: they merge on GitHub,
#   where no local check and no pre-push hook ever runs. Both bypass the gate.
#   Don't.
#
# USAGE
#   scripts/merge.sh [--base <branch>] [--dry-run] <pr>...
#
#   --base <branch>  land on <branch> instead of main
#   --dry-run        merge and check everything, then stop: no PR is
#                    retargeted and nothing is pushed to <base>. check.sh
#                    still runs in full on each merge commit, so it still
#                    posts its local/check statuses there, and pushes each
#                    one to origin as a scratch refs/local-check/<sha> for
#                    GitHub to accept them (deleted again straight after)
#
#   Run from any checkout of this repo. It is never touched: the merging
#   happens in a temporary detached worktree at origin/<base>, removed on exit.
#
#   Runs on Homelab (Linux): it needs bash 4 or newer for its associative
#   arrays, which macOS's /bin/bash 3.2 is not.
#
# STACKS
#   PRs land in the order given. Each one's base must be <base> or the head
#   branch of a PR earlier in the list, so a stack (B based on A's branch) is
#   given as `A B`. Every PR is read and judged before anything is merged; one
#   that is not open, or whose base is neither, refuses the whole run.
#
#   A stacked PR is retargeted to <base> *before* the push. GitHub only marks a
#   PR merged when its commits land in its own base, and B's base is A's
#   branch, which this never pushes to.
#
# ALL OR NOTHING
#   A merge conflict or a red check.sh on any merge commit stops the run with
#   nothing retargeted and nothing pushed to <base>. The check.sh that runs is the one in
#   the merged tree, so a PR that changes the gate is judged by the gate it
#   brings. Each run is minutes; that is the price of a green main.
#
#   The push is `git push origin HEAD:<base>`; for main, .githooks/pre-push
#   reads back the local/check the last check.sh posted on the tip and lets it
#   through. If the push fails after a retarget, the commands that undo the
#   retarget are printed.
# ---------------------------------------------------------------------------
set -euo pipefail

die() { printf 'merge.sh: %s\n' "$*" >&2; exit 1; }
usage() { die "usage: merge.sh [--base <branch>] [--dry-run] <pr>..."; }

base=main
dry_run=0
prs=()
while [ $# -gt 0 ]; do
    case "$1" in
        --base) [ $# -ge 2 ] || usage; base="$2"; shift ;;
        --dry-run) dry_run=1 ;;
        -h|--help) sed -n '2,/^# ----/s/^# \{0,1\}//p' "${BASH_SOURCE[0]}"; exit 0 ;;
        -*) usage ;;
        *) [[ "$1" =~ ^[0-9]+$ ]] || die "'$1' is not a PR number"; prs+=("$1") ;;
    esac
    shift
done
[ "${#prs[@]}" -gt 0 ] || usage

root="$(git rev-parse --show-toplevel 2>/dev/null)" || die "not inside a git checkout"
cd "$root"

git fetch --quiet origin || die "git fetch origin failed"
git rev-parse --quiet --verify "refs/remotes/origin/$base^{commit}" >/dev/null \
    || die "origin has no branch '$base'"

# --- Read and judge every PR before merging any ---------------------------------
declare -A seen=() head_of=() oid_of=() owner_of=() title_of=() url_of=() base_of=()
heads=()  # head branches of the PRs judged so far, in order
for n in "${prs[@]}"; do
    [ -z "${seen[$n]-}" ] || die "#$n is listed twice"
    seen[$n]=1
    # Fields joined by the unit separator, not a tab: tab is IFS whitespace to
    # `read`, so an empty field (a deleted fork's owner) would vanish and shift
    # every field after it one place left.
    info="$(gh pr view "$n" --json number,state,title,url,baseRefName,headRefName,headRefOid,headRepositoryOwner \
        --jq '[.state, .baseRefName, .headRefName, .headRefOid, .headRepositoryOwner.login, .url, .title]
              | map(. // "" | tostring) | join("\u001f")')" \
        || die "could not read #$n from GitHub"
    IFS=$'\x1f' read -r state pr_base head oid owner url title <<<"$info"

    [ "$state" = OPEN ] || die "#$n is $state, not open; nothing was merged or pushed"
    if [ "$pr_base" != "$base" ]; then
        stacked=0
        for h in "${heads[@]}"; do [ "$h" != "$pr_base" ] || stacked=1; done
        [ "$stacked" = 1 ] || die "#$n is based on '$pr_base', which is neither '$base' nor the head branch of a PR before it in this list; nothing was merged or pushed"
    fi
    heads+=("$head")
    head_of[$n]="$head"; oid_of[$n]="$oid"; owner_of[$n]="$owner"
    title_of[$n]="$title"; url_of[$n]="$url"; base_of[$n]="$pr_base"
done

# --- Merge and check each, in a worktree of its own -----------------------------
wt="$(mktemp -d "${TMPDIR:-/tmp}/wpbl-merge.XXXXXX")"
cleanup() {
    git worktree remove --force "$wt" 2>/dev/null \
        || { rm -rf "$wt"; git worktree prune; }
}
trap cleanup EXIT
git worktree add --quiet --detach "$wt" "origin/$base"

for n in "${prs[@]}"; do
    echo "== #$n ${title_of[$n]}"
    git -C "$wt" fetch --quiet origin "${oid_of[$n]}" \
        || die "could not fetch #$n's head ${oid_of[$n]}; nothing was pushed"
    if ! git -C "$wt" merge --quiet --no-ff \
        -m "Merge pull request #$n from ${owner_of[$n]}/${head_of[$n]}" \
        -m "${title_of[$n]}" "${oid_of[$n]}"; then
        die "#$n does not merge cleanly onto what is before it; nothing was pushed"
    fi
    check="$wt/scripts/check.sh"
    [ -f "$check" ] || die "the merge of #$n has no scripts/check.sh to gate it; nothing was pushed"
    (cd "$wt" && bash "$check") \
        || die "check.sh failed on the merge of #$n ($(git -C "$wt" rev-parse HEAD)); nothing was pushed"
done

tip="$(git -C "$wt" rev-parse HEAD)"
stacked=()
for n in "${prs[@]}"; do [ "${base_of[$n]}" = "$base" ] || stacked+=("$n"); done

if [ "$dry_run" = 1 ]; then
    echo
    echo "dry run: every merge is green; nothing was retargeted or pushed to $base."
    for n in "${stacked[@]}"; do echo "  would retarget #$n from '${base_of[$n]}' to '$base'"; done
    echo "  would push $tip to $base"
    exit 0
fi

# --- Retarget the stacked PRs, then push ----------------------------------------
for n in "${stacked[@]}"; do
    gh pr edit "$n" --base "$base" >/dev/null || die "could not retarget #$n to '$base'; nothing was pushed"
    echo "retargeted #$n from '${base_of[$n]}' to '$base'"
done

if ! git -C "$wt" push origin "HEAD:refs/heads/$base"; then
    echo "merge.sh: the push to $base failed; nothing landed." >&2
    for n in "${stacked[@]}"; do
        echo "  undo the retarget: gh pr edit $n --base ${base_of[$n]}" >&2
    done
    exit 1
fi

echo
for n in "${prs[@]}"; do echo "merged #$n  ${url_of[$n]}"; done
echo "$base is now $tip"
