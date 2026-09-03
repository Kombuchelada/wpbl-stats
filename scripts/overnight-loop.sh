#!/usr/bin/env bash
# Work this project unattended for a fixed wall-clock window, one unit of work
# per headless Claude process, serially.
#
# Same reason as scripts/epic-34-loop.sh and scripts/epic-93-loop.sh for the
# fresh process per unit: a session cannot clear its own context, so `claude -p`
# per unit is what keeps the window from filling up over a long run. What is new
# here is that there is no build order and no fixed list — the queue is chosen by
# each run from the live tracker, in this order:
#
#   1. an open `ready-for-agent` issue,
#   2. else the next tractable `needs-triage` issue,
#   3. else an improvement the run proposes itself, filed as an issue first.
#
# Nothing merges to main and nothing deploys. The window's whole output is **one
# branch** — `auto/overnight-<date>` — that every unit commits onto in turn, with
# a single PR opened over it by the first unit and pushed to by the rest. That is
# a deliberate choice for an unattended window: CI still runs on every push, but
# wpblstats.com is not changed by a process nobody is watching.
#
# One branch rather than a branch per unit, which is what this started as. Units
# cut off `main` independently cannot see each other, so two of them picking
# adjacent work (a sitemap change and a structured-data change, say) produce
# silently conflicting diffs and a review that has to hold six unmergeable PRs in
# its head at once. Serial commits onto one branch mean unit N reads unit N-1's
# work as ordinary history, and you review one thing.
#
# CLAUDE.md's "end every rendering session with the site online" rule is
# suspended for these runs, for the same reason epic-93-loop.sh suspended it: a
# hundred `dev-site.sh up` calls against branches nobody asked for is noise, and
# the last one would leave the tailnet serving whichever branch happened to be
# last. Bring it up attended when you review the stack.
#
# Runs with --dangerously-skip-permissions: every run has git push rights and
# reaches the DO/Cloudflare/Spaces credentials in this checkout. The prompt
# forbids applying any of it, but that is a prompt, not a sandbox.
#
# USAGE
#   scripts/overnight-loop.sh                  # start (or resume) a 24h window
#   HOURS=8 scripts/overnight-loop.sh          # a shorter window
#   scripts/overnight-loop.sh --reset          # discard the saved deadline, start fresh
#   scripts/overnight-loop.sh --status         # what the current window has done
#
# Start it detached so a closed terminal does not take it with you:
#   setsid nohup scripts/overnight-loop.sh > logs/overnight/driver.log 2>&1 &
#
# RESTARTING AFTER A USAGE LIMIT
# Handled in-process: a run that dies on a usage limit is not counted as a
# failure. The loop sleeps until the reset time the CLI printed (or a backoff, if
# it printed none) and retries the same unit. The deadline is stored on disk, so
# if the whole script is killed — reboot, closed laptop, OOM — re-running the
# same command resumes the same window rather than starting a new 24 hours.

set -uo pipefail
cd "$(dirname "$0")/.."

MODEL="${MODEL:-opus}"
EFFORT="${EFFORT:-medium}"
HOURS="${HOURS:-24}"
TIMEOUT="${TIMEOUT:-5400}"          # per unit, seconds
LIMIT_BACKOFF="${LIMIT_BACKOFF:-900}"  # fallback sleep when no reset time is printed
MAX_CONSEC_FAIL="${MAX_CONSEC_FAIL:-3}"

STATE="logs/overnight"
mkdir -p "$STATE"
DEADLINE_FILE="$STATE/deadline"
LEDGER="$STATE/ledger.md"
SKIPPED="$STATE/skipped.tsv"
LOCK="$STATE/lock"

# ---------------------------------------------------------------- subcommands

case "${1:-}" in
  --reset)
    rm -f "$DEADLINE_FILE"
    echo "deadline cleared; next start begins a fresh ${HOURS}h window"
    exit 0
    ;;
  --status)
    if [ -f "$DEADLINE_FILE" ]; then
      d=$(cat "$DEADLINE_FILE")
      echo "window ends $(date -d "@$d" -Is)  ($(( (d - $(date +%s)) / 60 )) min left)"
    else
      echo "no window in progress"
    fi
    echo
    [ -s "$LEDGER" ] && cat "$LEDGER"
    [ -s "$SKIPPED" ] && { echo; echo "skipped:"; cat "$SKIPPED"; }
    exit 0
    ;;
esac

# -------------------------------------------------------------------- the lock
# One driver at a time. A stale lock from a killed run must not block a resume,
# so the pid inside it is checked rather than trusted.
if [ -f "$LOCK" ] && kill -0 "$(cat "$LOCK" 2>/dev/null)" 2>/dev/null; then
  echo "already running as pid $(cat "$LOCK") — use --status, or kill it first" >&2
  exit 1
fi
echo $$ > "$LOCK"
trap 'rm -f "$LOCK"' EXIT

# ---------------------------------------------------------------- the deadline
# On disk, so a killed driver resumes the same window instead of granting itself
# another full one.
if [ -f "$DEADLINE_FILE" ] && [ "$(cat "$DEADLINE_FILE")" -gt "$(date +%s)" ]; then
  DEADLINE=$(cat "$DEADLINE_FILE")
  echo "=== resuming window, ends $(date -d "@$DEADLINE" -Is) ==="
else
  DEADLINE=$(( $(date +%s) + HOURS * 3600 ))
  echo "$DEADLINE" > "$DEADLINE_FILE"
  echo "=== new ${HOURS}h window, ends $(date -d "@$DEADLINE" -Is) ==="
fi

touch "$LEDGER" "$SKIPPED"

# ------------------------------------------------------------- the stack branch
# One branch for the whole window, recorded on disk so a resumed driver appends
# to the same stack instead of starting a second one beside it.
STACK_FILE="$STATE/branch"
if [ -s "$STACK_FILE" ]; then
  STACK=$(cat "$STACK_FILE")
else
  STACK="${STACK:-auto/overnight-$(date +%Y%m%d)}"
  echo "$STACK" > "$STACK_FILE"
fi
echo "=== stacking onto $STACK ==="

# ------------------------------------------------------------------ the prompt
# Passed verbatim to every run. It is long because an unattended run picks its
# own work: the constraints that would normally come from a ticket and a human
# have to be in here instead.
read -r -d '' PROMPT_TEMPLATE <<'EOF'
You are one unit of work in an unattended overnight loop on this repo. A fresh
process runs after you, so do exactly one thing, finish it properly, and stop.

## Orient first

Read CLAUDE.md, CONTEXT.md, and the `docs/adr/` index before choosing anything.
The ADRs are decisions already made — implement within them, do not relitigate
them. `docs/agents/` carries the issue-tracker, triage-label, styling and domain
conventions, and they are binding.

## Choose one unit of work, in this order

`logs/overnight/skipped.tsv` lists what earlier runs judged untractable — do not
re-pick anything in it. **`git log origin/main..HEAD` is what earlier units in
this window already built** — read it before choosing, and do not duplicate,
undo, or quietly conflict with any of it.

0. If an earlier unit filed an issue and did not finish it — an open issue with
   no label, no linked PR, and no commit for it in that log — pick that up
   before filing anything new.

1. An open issue labelled `ready-for-agent`.
2. Otherwise, the next **tractable** open `needs-triage` issue. Tractable means:
   it is a real change to this repo, you can judge it done from the ticket plus
   the codebase, and it does not need a human decision, a credential you do not
   have, or a change to running infrastructure. Prefer smaller and
   self-contained; prefer things that improve the site itself over meta-work.
   Note that `needs-triage` means nobody has yet decided this issue *should* be
   done. If the ticket describes something whose value is genuinely a judgement
   call, treat it as untractable and leave it for its owner.
3. Otherwise, propose your own improvement, in keeping with the site's purpose
   and philosophy as CONTEXT.md and the ADRs describe them. File it as a GitHub
   issue first, with the reasoning, so the work is reviewable as a decision
   before it is reviewable as a diff.

If you pick nothing — everything left needs a human — append a line to
`logs/overnight/skipped.tsv` for each issue you rejected and why (tab-separated:
`#<n><TAB><reason>`), and exit with the single line `NO WORK AVAILABLE`.

## Do the work

**You are already on branch `BRANCH_NAME` and you must not create another one.**
It is a stack that earlier units in this window have committed onto, and yours goes
on top. Do not branch, do not rebase, do not touch `main`.

Implement it. Test it the way this repo tests things. Then `/code-review` your
own diff — `git diff origin/main...HEAD` is the window's work, but review *your*
commits — and act on what it finds.

Commit with a message that stands on its own in a stack of them, and push. Then:

- If a PR is already open for this branch (`gh pr view --json url`), your push
  updated it. Append a short section to its body for your commit
  (`gh pr edit --body`), preserving what is already there.
- If there is no PR yet, open one with `gh pr create` describing the window's
  work so far.

Comment on the issue you worked with the PR link, and leave it **open** — a
human merges, and merging is what closes it.

## Guardrails — this is unattended

- **Never push to `main`, never merge a PR, never deploy.** No `terraform
  apply`, no ssh to the droplet, no Cloudflare or DNS writes, no changes to
  anything running. Infra work means changing code under `terraform/` and
  `deploy/`, and at most reading state or running a `plan`.
- **Do not rewrite history.** No rebase, no amend, no force-push, no revert of
  an earlier unit's commit. If you believe an earlier unit got something wrong,
  say so in a commit message and a PR comment and leave it for the reviewer.
- **Do not touch the older per-unit `auto/<issue>-*` branches** from earlier in
  this window; they are separate open PRs.
- **Do not run `scripts/dev-site.sh`.** CLAUDE.md's hosting rule is suspended
  for this loop; the stack is brought up attended at review time.
- **Never start something in the background and end your turn to wait for it.**
  This is a headless run and it exits the moment you stop producing output, so a
  turn ending "I'll wait for CI" kills the session with the work uncommitted.
  Run long things in the foreground. Do not wait for CI at all — push, open the
  PR, and stop; CI reports onto the PR by itself.
- Record any provider quirk you discover in `docs/api-recon.md` in the same
  pass, per CLAUDE.md.
- If you hit something genuinely high-stakes where guessing is worse than
  waiting, stop: say in an issue comment what you stopped on and why, add the
  issue to `logs/overnight/skipped.tsv`, and end the session.

## Last line

End your final message with exactly one of these, on its own line:
`DONE #<issue> <pr-url>` or `NO WORK AVAILABLE` or `STOPPED <one-line reason>`.
EOF

# ------------------------------------------------------------------- the loop

unit=0
consec_fail=0

# The CLI prints its own reset time on a usage limit. Parse it back out so the
# sleep is exactly as long as it needs to be, and fall back to a flat backoff
# when the message does not carry one.
sleep_until_reset() {
  local log="$1" now target secs
  now=$(date +%s)

  # "resets 11:40am (America/Los_Angeles)", "resets at 3pm", "try again at ...".
  # The trailing parenthetical is a timezone label `date` cannot read, so drop it
  # — the times the CLI prints are already local.
  target=$(grep -oiE '(reset[a-z]* (at |on )?|try again (at |after )?)[^.|"·]*' "$log" 2>/dev/null \
             | tail -1 | sed -E 's/^[^ ]+ (at |on |after )?//; s/\(.*//; s/ *$//')
  if [ -n "$target" ] && secs=$(date -d "$target" +%s 2>/dev/null); then
    if [ "$secs" -gt "$now" ] && [ $((secs - now)) -lt 86400 ]; then
      echo "=== usage limit; sleeping until $target ($(( (secs - now) / 60 )) min) ==="
      sleep $((secs - now + 60))
      return
    fi
  fi
  echo "=== usage limit, no parseable reset; sleeping ${LIMIT_BACKOFF}s ==="
  sleep "$LIMIT_BACKOFF"
}

while [ "$(date +%s)" -lt "$DEADLINE" ]; do
  unit=$((unit + 1))
  log="$STATE/unit-$(printf %03d "$unit").log"
  remaining=$(( (DEADLINE - $(date +%s)) / 60 ))
  echo "=== unit $unit  $(date -Is)  ${remaining} min left in window  → $log ==="

  # Put the unit on the stack branch, keeping every earlier unit's commits.
  #
  # `reset --hard` with no ref discards only the working tree, so a unit that
  # died mid-edit does not leak into the next one's diff while the committed
  # history survives. Deliberately no `git clean`: this checkout carries
  # untracked things that are not disposable — `archive.local-capture/` holds
  # 415 MB that exists nowhere else (#160) and is not in .gitignore, so a
  # `clean -fd` here would destroy it. A stray untracked file surviving into the
  # next unit is the cheaper failure by a wide margin.
  git reset --hard >/dev/null 2>&1
  git fetch origin --quiet
  if git show-ref --verify --quiet "refs/heads/$STACK"; then
    git checkout "$STACK" --quiet || {
      echo "=== could not check out $STACK — stopping ==="; exit 1; }
  else
    git checkout -b "$STACK" origin/main --quiet || {
      echo "=== could not cut $STACK off origin/main — stopping ==="; exit 1; }
  fi
  # Push up front so the branch exists remotely and CI has started by the time a
  # unit wants to open a PR over it.
  git push -u origin "$STACK" --quiet 2>/dev/null

  # Cap the run at the shorter of TIMEOUT and what is left in the window, so a
  # unit cannot run hours past the deadline.
  cap=$TIMEOUT
  left=$(( DEADLINE - $(date +%s) ))
  [ "$left" -lt "$cap" ] && cap=$left
  [ "$cap" -lt 300 ] && { echo "=== under 5 min left — stopping ==="; break; }

  prompt="${PROMPT_TEMPLATE//BRANCH_NAME/$STACK}"

  unit_started=$(date +%s)
  timeout "$cap" claude -p "$prompt" \
    --model "$MODEL" \
    --effort "$EFFORT" \
    --name "overnight unit $unit" \
    --dangerously-skip-permissions \
    2>&1 | tee "$log"
  rc=${PIPESTATUS[0]}

  # A usage limit is not a failure — it is the thing this loop exists to ride
  # out. Sleep it off and retry the same unit without burning the failure count.
  # The CLI says "You've hit your session limit · resets 11:40am (America/...)".
  # The first version of this matched only "usage limit" and missed exactly that,
  # so the loop burned its three-failure budget in three seconds and stopped —
  # the one thing the wrapper exists to survive. Match the family, not a phrase.
  if grep -qiE "usage limit|session limit|rate.?limit|quota (exceeded|reached)|too many requests|hit your .{0,24}limit|limit .{0,12}reset" "$log"; then
    sleep_until_reset "$log"
    unit=$((unit - 1))
    continue
  fi

  last=$(grep -oE '^(DONE #[0-9]+.*|NO WORK AVAILABLE|STOPPED .*)$' "$log" | tail -1)

  if [ "$rc" -eq 124 ]; then
    echo "$(date -Is)  unit $unit  TIMEOUT after ${cap}s  ($log)" >> "$LEDGER"
    consec_fail=$((consec_fail + 1))
  elif [ "$rc" -ne 0 ]; then
    echo "$(date -Is)  unit $unit  EXIT $rc  ($log)" >> "$LEDGER"
    consec_fail=$((consec_fail + 1))
  elif [ "$last" = "NO WORK AVAILABLE" ]; then
    # Nothing tractable is a real state, not an error, but spinning on it wastes
    # the window. Back off and re-ask later — the tracker may have changed.
    echo "$(date -Is)  unit $unit  no work available" >> "$LEDGER"
    echo "=== nothing tractable; backing off ${LIMIT_BACKOFF}s before re-asking ==="
    sleep "$LIMIT_BACKOFF"
    consec_fail=0
  else
    echo "$(date -Is)  unit $unit  ${last:-finished, no marker}  ($log)" >> "$LEDGER"
    consec_fail=0
  fi

  # A unit that dies in seconds is an environment problem, not a work problem.
  # Without this, three of them exhaust MAX_CONSEC_FAIL before anyone could look.
  if [ "$consec_fail" -gt 0 ] && [ $(( $(date +%s) - unit_started )) -lt 120 ]; then
    echo "=== unit failed in under 2 min — pausing ${LIMIT_BACKOFF}s before retrying ==="
    sleep "$LIMIT_BACKOFF"
  fi

  if [ "$consec_fail" -ge "$MAX_CONSEC_FAIL" ]; then
    echo "=== $consec_fail consecutive failures — stopping. See $STATE/ ==="
    echo "$(date -Is)  driver stopped: $consec_fail consecutive failures" >> "$LEDGER"
    exit 1
  fi
done

echo "=== window closed $(date -Is) ==="
rm -f "$DEADLINE_FILE"
echo
cat "$LEDGER"
echo
echo "the window's branch: $STACK"
git --no-pager log --oneline "origin/main..$STACK" 2>/dev/null | sed 's/^/  /'
echo
echo "PR over it:"
gh pr list --state open --head "$STACK" --json number,title \
  --jq '.[] | "  #\(.number)  \(.title)"'
rm -f "$STACK_FILE"
