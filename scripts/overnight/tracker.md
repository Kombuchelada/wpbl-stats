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
  turn ending "I'll wait for the tests" kills the session with the work
  uncommitted. Run long things in the foreground. There is no CI to wait for
  (docs/adr/0013-ci-is-local-and-github-only-records-the-verdict.md): run the tests yourself before you push, then
  push, open the PR, and stop; the gate runs when a human merges.
- Record any provider quirk you discover in `docs/api-recon.md` in the same
  pass, per CLAUDE.md.
- If you hit something genuinely high-stakes where guessing is worse than
  waiting, stop: say in an issue comment what you stopped on and why, add the
  issue to `logs/overnight/skipped.tsv`, and end the session.

## Last line

End your final message with exactly one of these, on its own line:
`DONE #<issue> <pr-url>` or `NO WORK AVAILABLE` or `STOPPED <one-line reason>`.
