#!/usr/bin/env bash
# Work this project unattended for a fixed wall-clock window, one unit of work
# per headless Claude process, serially.
#
# Same reason as scripts/epic-34-loop.sh and scripts/epic-93-loop.sh for the
# fresh process per unit: a session cannot clear its own context, so `claude -p`
# per unit is what keeps the window from filling up over a long run. What is new
# here is that there is no build order and no fixed list: each run chooses its own
# work from a **brief** in scripts/overnight/, selected with MODE. The driver does
# not know or care what the brief says — it owns the window, the branch, the
# usage-limit backoff and the ledger, and nothing about what to build.
#
# Nothing merges to main and nothing deploys. The window's whole output is **one
# branch** — `auto/overnight-<date>` — that every unit commits onto in turn, with
# a single PR opened over it by the first unit and pushed to by the rest. That is
# a deliberate choice for an unattended window: units run the tests themselves,
# the gate (scripts/check.sh) runs when a human merges with scripts/merge.sh, and
# wpblstats.com is not changed by a process nobody is watching (ADR-0013).
#
# One branch rather than a branch per unit, which is what this started as. Units
# cut off `main` independently cannot see each other, so two of them picking
# adjacent work (a sitemap change and a structured-data change, say) produce
# silently conflicting diffs and a review that has to hold six unmergeable PRs in
# its head at once. Serial commits onto one branch mean unit N reads unit N-1's
# work as ordinary history, and you review one thing.
#
# Whether CLAUDE.md's "end every rendering session with the site online" rule
# applies is the brief's call, not the driver's. `tracker` suspends it, for the
# reason epic-93-loop.sh did: a hundred `dev-site.sh up` calls against branches
# nobody asked for is noise. `bold` requires the opposite — it is visual work, and
# doing it without looking at the page is guessing — so that brief brings the site
# up and deliberately leaves it running for the next unit and for the morning.
#
# Runs with --dangerously-skip-permissions: every run has git push rights and
# reaches the DO/Cloudflare/Spaces credentials in this checkout. The prompt
# forbids applying any of it, but that is a prompt, not a sandbox.
#
# USAGE
#   scripts/overnight-loop.sh                  # start (or resume) a 24h window
#   MODE=bold scripts/overnight-loop.sh        # a different brief (scripts/overnight/*.md)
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
    # The branch goes with the deadline. A window that died abnormally leaves both
    # behind, and clearing only the deadline starts a "new" window that silently
    # appends to the previous window's branch. That is not just untidy: a stale
    # branch predating this script being tracked gets checked out by unit 1, and
    # git deletes the running driver off disk on the way. Observed, once.
    rm -f "$DEADLINE_FILE" "$STATE/branch"
    echo "deadline and branch cleared; next start begins a fresh ${HOURS}h window"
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
  # A recorded branch that does not carry this script is a leftover from a window
  # that predates it being tracked. Checking it out deletes the driver mid-run —
  # bash reads its own file lazily, so the loop dies in a way that looks like
  # nothing. Refuse instead, and name the fix.
  if git show-ref --verify --quiet "refs/heads/$STACK" \
     && ! git cat-file -e "$STACK:scripts/overnight-loop.sh" 2>/dev/null; then
    echo "recorded branch $STACK predates scripts/overnight-loop.sh being tracked;" >&2
    echo "checking it out would delete this script mid-run. Run --reset first." >&2
    exit 1
  fi
else
  STACK="${STACK:-auto/overnight-$(date +%Y%m%d)}"
  echo "$STACK" > "$STACK_FILE"
fi
echo "=== stacking onto $STACK ==="

# ------------------------------------------------------------------ the prompt
# Passed verbatim to every run, with BRANCH_NAME substituted. It lives in its own
# file rather than in this script because *what to work on* is the part that
# changes between windows, and the loop machinery is the part that should not:
# `MODE=bold` swaps the brief without touching a line of the driver.
#
#   scripts/overnight/tracker.md — work the issue tracker, then propose small things
#   scripts/overnight/bold.md    — build visible features, and look at them
#
MODE="${MODE:-tracker}"
PROMPT_FILE="${PROMPT_FILE:-scripts/overnight/$MODE.md}"
[ -r "$PROMPT_FILE" ] || { echo "no prompt file at $PROMPT_FILE (MODE=$MODE)" >&2; exit 1; }
PROMPT_TEMPLATE="$(cat "$PROMPT_FILE")"
echo "=== brief: $PROMPT_FILE ==="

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
  # history survives. Deliberately no `git clean`: this checkout is one a human
  # works in and it carries untracked things that are not disposable. The case
  # that made the point was `archive.local-capture/` — 415 MB that existed
  # nowhere else (#160), untracked, not in .gitignore, one `clean -fd` from gone.
  # That tree moved to $WPBL_DATA_ROOT/wpbl-only/frozen-capture on 2026-09-05 and only
  # a tracked symlink is left here, so it is safe now and the rule is not about
  # it any more. A stray untracked file surviving into the next unit is the
  # cheaper failure by a wide margin, whatever the file is.
  git reset --hard >/dev/null 2>&1
  git fetch origin --quiet
  if git show-ref --verify --quiet "refs/heads/$STACK"; then
    git checkout "$STACK" --quiet || {
      echo "=== could not check out $STACK — stopping ==="; exit 1; }
  else
    git checkout -b "$STACK" origin/main --quiet || {
      echo "=== could not cut $STACK off origin/main — stopping ==="; exit 1; }
  fi
  # Push up front so the branch exists remotely by the time a unit wants to open
  # a PR over it.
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
