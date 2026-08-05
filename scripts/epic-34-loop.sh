#!/usr/bin/env bash
# Work the epic #34 children one at a time, each in its own headless Claude
# process. The separate process is the point: a session cannot clear its own
# context, so a fresh `claude -p` per issue is what keeps the window from
# filling up across eight issues of infrastructure work.
#
# Serial by design — the children are in build order and each one lands on the
# previous one's code. Each run ends in /land (commit, push, tear down), so the
# tree is clean before the next process starts.
#
# Runs with --dangerously-skip-permissions. Every run has git push rights and
# reaches the DO/Cloudflare/Spaces credentials the epic provisions. Since #41 it
# also has root on the live droplet over Tailscale SSH, so a run can now change
# what the site is actually serving. Start it under tmux and expect it to run for
# hours.
set -uo pipefail
cd "$(dirname "$0")/.."

# #43 first, not #42: the droplet is live but serving an empty archive, and every
# remaining ticket is easier to judge against a site with real data in it.
#
# #46 is deliberately absent. Cutover moved the nameservers and put the site in
# front of the public — the one step in this epic that should not happen while
# nobody is watching, and the one whose acceptance criteria a headless run cannot
# honestly evaluate. It was done attended on 2026-08-05, which is how it should be
# done again if this epic is ever replayed against a new zone.
#
# #39, #40 and #41 are closed; pass them explicitly if you ever need to redo one.
ISSUES=("$@")
[ ${#ISSUES[@]} -eq 0 ] && ISSUES=(43 42 44 45)

LOGDIR="logs/epic-34"
mkdir -p "$LOGDIR"

# Passed verbatim to each run. The "pause" clause matters mechanically as well
# as socially: headless has no one to ask, so pausing means stopping with the
# issue left open and the reasoning in a comment — which is exactly the signal
# the loop gate below reads to stop the run.
read -r -d '' PROMPT_TEMPLATE <<'EOF'
/implement GitHub issue #NNN in this repo. Read it with `gh issue view NNN`;
epic #34 carries the surrounding decisions and build order.

This will be an unattended session. For anything ambiguous, use your best
judgement and note any caveats in the ticket comments. If something is high
stakes enough, feel free to pause until I return — leave the issue open, say
in a comment what you stopped on and why, and stop there rather than guessing.

When the work is complete, run /land, then close the issue.
EOF

for n in "${ISSUES[@]}"; do
  log="$LOGDIR/issue-$n.log"
  echo "=== #$n  $(date -Is)  → $log ==="

  claude -p "${PROMPT_TEMPLATE//NNN/$n}" \
    --dangerously-skip-permissions \
    2>&1 | tee "$log"

  # An issue left open means the run either failed or deliberately paused.
  # Either way the next issue builds on work that isn't there, so stop and
  # let a human read the comment.
  state=$(gh issue view "$n" --json state -q .state 2>/dev/null || echo UNKNOWN)
  if [ "$state" != "CLOSED" ]; then
    echo "=== #$n left $state — stopping. See the issue comments and $log ==="
    exit 1
  fi
  echo "=== #$n closed  $(date -Is) ==="
done

echo "=== all issues closed: ${ISSUES[*]} ==="
