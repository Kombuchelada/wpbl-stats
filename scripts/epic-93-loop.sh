#!/usr/bin/env bash
# Work the epic #93 children one at a time, each in its own headless Claude
# process. Same shape as scripts/epic-34-loop.sh, and for the same reason: a
# session cannot clear its own context, so a fresh `claude -p` per issue is what
# keeps the window from filling up across seven issues.
#
# What is different from #34: each issue gets its **own branch, stacked on the
# previous one**. The children are serially dependent by construction — #95
# cannot honestly declare a freshness until #94 stops invalidating every page
# every 60 seconds, and #99 leans on the Cache Rule #48 adds — so branch N is
# cut from branch N-1, not from main. Nothing merges to main here. The stack is
# reviewed and landed attended, in one pass, at the end.
#
# Runs with --dangerously-skip-permissions: every run has git push rights and
# reaches the DO/Cloudflare credentials in this checkout. The prompt forbids
# applying any of it — see the guardrails below — but that is a prompt, not a
# sandbox. Start it under tmux and expect it to run for hours.
set -uo pipefail
cd "$(dirname "$0")/.."

MODEL="${MODEL:-opus}"
EFFORT="${EFFORT:-medium}"
TIMEOUT="${TIMEOUT:-10800}"   # per issue, seconds — implement + code-review + land + CI wait

# Build order, and the branch each issue lands on. Order is the epic's own
# sub-issue order, which is already dependency order:
#   94  the data-version defect        — prerequisite for every freshness claim
#   95  freshness type + Cache-Control — the mechanism
#   96  strip Age at Caddy             — without it the edge may never cache at all
#   48  the Cloudflare Cache Rule      — tells the edge to respect the above
#   97  robots.txt
#   98  HEAD -> GET
#   99  let the edge absorb 404s       — wants #48's rule in place
#  110 the abandoned-entry render race  — not a child of #93, but found by #99's
#      landing and made worse by #94, so it stacks on the same branch chain and
#      is fixed before any of this is applied
ISSUES=(94 95 96 48 97 98 99 110)
declare -A BRANCH=(
  [94]="epic-93/94-data-version"
  [95]="epic-93/95-page-freshness"
  [96]="epic-93/96-strip-age"
  [48]="epic-93/48-cache-rule"
  [97]="epic-93/97-robots-txt"
  [98]="epic-93/98-head-requests"
  [99]="epic-93/99-scanner-404s"
  [110]="epic-93/110-abandoned-entry-race"
)

# Pass issue numbers to run a subset; the base branch is still the one before it
# in the full order, so a subset resumes a partly-built stack correctly.
if [ $# -gt 0 ]; then
  SELECTED=("$@")
else
  SELECTED=("${ISSUES[@]}")
fi

LOGDIR="logs/epic-93"
mkdir -p "$LOGDIR"

base_for() {
  local target="$1" prev="main"
  for n in "${ISSUES[@]}"; do
    [ "$n" = "$target" ] && { echo "$prev"; return; }
    prev="${BRANCH[$n]}"
  done
  echo main
}

# Passed verbatim to each run, with NNN substituted. The guardrails are the
# whole reason this reads longer than #34's: this epic's children touch the
# Caddyfile, terraform and the cache in front of a live site, and an unattended
# run must change the *code* for those without touching the running thing.
read -r -d '' PROMPT_TEMPLATE <<'EOF'
/mattpocock-skills:implement GitHub issue #NNN in this repo. Read it with
`gh issue view NNN`; the parent epic #93 and ADR-0007 carry the surrounding
decisions, the rejected alternatives and the build order — read both before you
start. The ticket bodies were grilled to a decision, so where a ticket states a
choice, implement that choice rather than re-opening it.

You are already on the branch this work belongs on (BRANCH_NAME), cut from the
previous child's branch and pushed with an upstream. Commit and push here.

This is an unattended session. Guardrails:

- **Do not deploy and do not apply.** No `terraform apply`, no ssh to the
  droplet, no Cloudflare API writes, no changes to the running site. Infra work
  on this epic means changing the code in `terraform/` and `deploy/` and, at
  most, reading state or running a `plan`. The stack is reviewed and deployed
  attended once the whole epic is built.
- **Stay on your branch.** Do not merge, rebase onto, or push to `main`, and do
  not touch the other `epic-93/*` branches.
- **Do not bring the site online.** CLAUDE.md's hosting rule is deliberately
  suspended for this run — the epic driver brings the finished stack up once at
  the end. Skip `scripts/dev-site.sh`.
- **Never start something in the background and end your turn to wait for it.**
  This is a headless run: it exits the moment you stop producing output, so a
  turn that ends "I'll wait for the suite to report" kills the session with the
  work uncommitted. Run long things in the foreground and wait inline, however
  long they take. (This is what happened on #110's first attempt.)
- For anything genuinely ambiguous, use your best judgement and record the
  caveat in a ticket comment. If something is high-stakes enough that guessing
  is worse than waiting, stop: leave the issue open, say in a comment what you
  stopped on and why, and end the session there.

When the work is complete, run /land — but note that with nothing hosted there
is nothing to tear down, and `main` is not where this lands. Then close the
issue with `gh issue close NNN` and a comment naming the branch the work is on.
EOF

for n in "${SELECTED[@]}"; do
  branch="${BRANCH[$n]}"
  base=$(base_for "$n")
  log="$LOGDIR/issue-$n.log"

  if [ "$(gh issue view "$n" --json state -q .state 2>/dev/null)" = "CLOSED" ]; then
    echo "=== #$n already closed — skipping ==="
    continue
  fi

  echo "=== #$n  $(date -Is)  branch $branch off $base  → $log ==="

  # Resuming a half-built stack must not throw away the branch's commits, so
  # create only when it isn't there yet.
  if git show-ref --verify --quiet "refs/heads/$branch"; then
    git checkout "$branch" || exit 1
  else
    git checkout -b "$branch" "$base" || exit 1
  fi

  # Push up front so /land has an upstream to compare against and CI has run
  # by the time it looks.
  git push -u origin "$branch" || exit 1

  prompt="${PROMPT_TEMPLATE//NNN/$n}"
  prompt="${prompt//BRANCH_NAME/$branch}"

  timeout "$TIMEOUT" claude -p "$prompt" \
    --model "$MODEL" \
    --effort "$EFFORT" \
    --name "epic-93 #$n" \
    --dangerously-skip-permissions \
    2>&1 | tee "$log"

  rc=${PIPESTATUS[0]}
  if [ "$rc" -ne 0 ]; then
    echo "=== #$n run exited $rc (124 = hit the ${TIMEOUT}s timeout) — stopping. See $log ==="
    exit 1
  fi

  # An issue left open means the run either failed or deliberately paused.
  # Either way the next child stacks on work that isn't there, so stop.
  state=$(gh issue view "$n" --json state -q .state 2>/dev/null || echo UNKNOWN)
  if [ "$state" != "CLOSED" ]; then
    echo "=== #$n left $state — stopping. See the issue comments and $log ==="
    exit 1
  fi
  echo "=== #$n closed  $(date -Is)  on $branch ==="
done

echo "=== epic #93 children done: ${SELECTED[*]} ==="
echo "=== top of stack: ${BRANCH[${SELECTED[-1]}]} ==="
