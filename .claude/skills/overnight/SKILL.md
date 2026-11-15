---
name: overnight
description: Run an unattended window of work on this project — a fixed number of hours, one headless Claude per unit, serially onto one branch, surviving usage limits. Use when the user says "run overnight", "work on this for N hours", "let it run", "start a window", or asks for unattended or AFK work on the site.
---

# Run an unattended window

One command does the whole thing. Do not improvise a loop of `claude -p` calls and
do not spawn subagents to do this — `scripts/overnight-loop.sh` exists because the
failure modes are all in the plumbing, and it carries fixes for every one that has
already bitten (see below).

```sh
setsid nohup ./scripts/overnight-loop.sh > logs/overnight/driver.log 2>&1 &
```

`setsid nohup` is not optional. Without it a closed terminal takes the window with it.

## Pick the brief

The driver owns the window, the branch, the backoff and the ledger. **What to work
on** is a brief in `scripts/overnight/`, chosen with `MODE`:

| `MODE`    | The brief |
| --------- | --------- |
| `tracker` | *(default)* Work `ready-for-agent`, then tractable `needs-triage`, then propose small improvements. Produces plumbing and correctness work. Does not host the site. |
| `bold`    | Build visible features — layout, visualisation, navigation, density, small screens. Hosts the site and requires the run to look at it. Forbids data-model changes. |

```sh
MODE=bold HOURS=12 setsid nohup ./scripts/overnight-loop.sh > logs/overnight/driver.log 2>&1 &
```

Other knobs, all defaulted: `HOURS` (24), `TIMEOUT` (5400s per unit), `MODEL`
(opus), `EFFORT` (medium), `LIMIT_BACKOFF` (900s), `MAX_CONSEC_FAIL` (3).

To write a new brief, copy `scripts/overnight/bold.md` and keep two things: the
literal token `BRANCH_NAME`, which the driver substitutes, and the closing
contract that the last line is `DONE #<issue> <pr-url>`, `NO WORK AVAILABLE` or
`STOPPED <reason>` — the loop reads that line to decide whether to continue.

## Then

1. **Tell the user the window's end time and the branch**, both of which the
   driver prints on startup. Do not tell them how to check on it; they know.
2. **Leave it alone.** It is serial by design. Do not start a second driver — the
   lock will refuse it, and racing it is the one thing that corrupts the stack.

## What it produces

One branch, `auto/overnight-<date>`, with one commit per unit and a single PR over
it that each unit appends to. Nothing merges to `main` and nothing deploys: units run
the tests themselves, the gate (`scripts/check.sh`) runs when you merge the PR with
`scripts/merge.sh`, and production is not changed by a process nobody is watching.

Review it as one thing in the morning. Expect to hand-resolve where two units
touched adjacent code — they run serially and read each other's history, but a
brief's own tests can still disagree across units.

## Checking on it

```sh
./scripts/overnight-loop.sh --status     # deadline, ledger, skip list
./scripts/overnight-loop.sh --reset      # discard the stored deadline
```

Per-unit transcripts are `logs/overnight/unit-NNN.log`. The ledger is the summary;
read a unit log only when the ledger says that unit failed.

## Restarting

The deadline is stored on disk, so re-running the same command after a reboot, a
closed laptop or an OOM **resumes the same window and the same branch** rather than
granting itself another full one. Usage limits are handled in-process: the loop
parses the reset time out of the CLI's message, sleeps until then, and retries the
same unit without spending a failure.

## Never

- **Never edit `scripts/overnight-loop.sh` while a window is running.** Bash reads
  a script incrementally by byte offset, so an in-place edit corrupts the running
  driver mid-loop. Stop it, edit, relaunch — the deadline survives.
- **Always `--reset` before starting an unrelated window.** The deadline and the
  branch are both stored, on purpose, so a killed driver resumes rather than
  restarting. The flip side is that a *new* window inherits the old branch unless
  you clear it. The driver now refuses the worst case — a recorded branch that
  predates the script being tracked, which git deletes off disk when unit 1
  checks it out — but refusing is not the same as being tidy.
- **Never add `git clean` to the per-unit reset.** The per-unit `git reset --hard`
  is deliberately ref-less so it discards only the working tree. The case that
  taught this was `archive.local-capture/` — untracked, not in `.gitignore`, and
  415 MB that existed nowhere else (#160), one `clean -fd` from gone. That
  particular tree is out of the blast radius since 2026-09-05: it lives at
  `$WPBL_DATA_ROOT/wpbl-only/frozen-capture`, is in the Vault, and what is left in the
  checkout is a *tracked* symlink `clean` will not touch. The rule stands anyway,
  because `clean`'s blast radius is every untracked file in a checkout a human
  works in, and the next irreplaceable one will not announce itself either.
- Never let a brief tell a unit to wait for anything, or to start something in the
  background and end its turn — a headless run exits the moment it stops producing
  output, which kills the session with the work uncommitted.
