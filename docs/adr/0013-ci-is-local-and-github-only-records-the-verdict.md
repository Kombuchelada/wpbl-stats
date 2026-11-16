# CI is local, and GitHub only records the verdict

## Status

Accepted — 2026-11-15 (#243). Supersedes the CI and deploy half of ADR-0002 ("Deploys are
CI-driven") and the CI paragraphs of `deploy/README.md` as they stood before it.

## Context

From 2026-08-05 to 2026-11-15 everything between a push and production was one GitHub
Actions workflow, `ci.yml`. A `pick` job on a hosted runner asked whether either of
Homelab's two self-hosted runners was online (#51); the suite (`test`) and the archive
gate (`reconcile-archive`, ReconciliationTests over every archived game, #18) ran there or
on `ubuntu-latest`; `publish` built the web and capture images on a hosted runner and
pushed them to a private GHCR package; `deploy` joined the tailnet as `tag:ci` (or, from
Homelab, as itself) and ran `deploy/deploy.sh <sha>` on the droplet with the run's
`GITHUB_TOKEN` piped in for the pull. A manual-only `canary.yml` ran the suite on two
hosted cores to catch the races a 32-core box hides.

By 2026-11-15 none of that was working, and most of it could not have been made to mean
anything even when it was:

- **The runners were offline.** Both Homelab services had stopped, so every run went
  hosted, and there the S3 tests failed: Docker Hub no longer serves the pinned
  `minio/minio:RELEASE.2025-09-07T16-13-09Z` (#241). Every push since 2026-11-02 was red;
  `main` had last been green on 2026-09-06. The visible cost was a failure email per push.
- **A red run blocked nothing but the deploy job.** Branch protection and rulesets both
  answer `403 Upgrade to GitHub Pro` on this private repository, so no status — GitHub's
  own or anyone's — can be *required* before a merge. What CI enforced, it enforced only by
  being the sole path to production.
- **That path was replaceable by hand, and was replaced.** The deploy of `3c13346`
  (#229/#234/#240) went out from Homelab that day without GHCR: the full suite (990 tests)
  and the archive gate (259) on the merged commit, `docker build --target web`,
  `docker save | gzip | ssh deploy@wpbl-stats-1 'gunzip | docker load'`, then `deploy.sh`
  with no token, which takes its "already in the local cache" branch.
- **The machine that can run the real gate is Homelab anyway.** The archive mirror lives
  on its disk; a hosted runner only ever saw the committed fixtures.

## Decision

**Nothing runs on GitHub.** The workflows, the `pick-runner` action, the runner-probe
token script and `CiPolicyTests` are deleted; `scripts/homelab-runner.sh` survives only to
`remove` the old runners. GitHub's part shrinks to holding the code, the PRs, and one
commit status per checked commit. Four local pieces carry the gate, and every path to
`main` or to production goes through them:

1. **`scripts/check.sh` is the one gate.** It runs the full `dotnet test` on a clean
   checkout's HEAD and then, where the archive mirror exists, the archive gate. It refuses
   a dirty tree, so a verdict belongs to a commit. It posts the verdict as a GitHub
   **commit status**, context `local/check` — free on a private repo and shown on the PR
   page — with a description naming the host and what ran:
   `homelab · 990 tests · archive gate 259`, or `… · archive gate skipped`, or what failed.
   The zero-tests guard that lived in `ci.yml` moves here: a run that counted no tests is
   a failure, because `dotnet test` exits 0 when a filter matches nothing.
   `--few-cores` replaces the canary: the suite pinned to two cores, posted under
   `local/few-cores` so its green can never stand in for the gate's.
2. **A tracked `pre-push` hook (`.githooks/pre-push`) guards `main`.** A push to
   `refs/heads/main` is refused unless the pushed commit has a successful `local/check`,
   and, on a machine that has the mirror, one that ran the archive gate. Other refs pass
   unchecked. `scripts/setup-hooks.sh` turns it on once per clone, by writing a dispatcher
   into the clone's shared `.git/hooks/pre-push` that runs the checked-out tree's tracked
   hook. Not `core.hooksPath`: Claude Code rewrites a relative one to the main checkout's
   absolute `.githooks` every time it creates an agent worktree, and with the main checkout
   on an older branch that silently switched the gate off (seen while building this).
3. **`scripts/merge.sh <pr>...` is the way onto `main`.** It merges each PR in order in a
   temporary worktree, stack-aware, with GitHub's own merge-commit message; runs
   `check.sh` on each merge commit; retargets stacked PRs; and pushes, through the hook.
   GitHub marks a PR merged when its commits land on its base.
4. **`scripts/ship.sh [--capture] [<sha>]` is the only path to production.** It refuses a
   commit that is not on `origin/main`, or whose `local/check` is missing, red, or green
   without the archive gate — the deploy gate is the archive gate, as it was in `ci.yml`.
   Then it builds the image from that exact commit, ships it box to box with `docker save
   | ssh docker load`, and runs `deploy.sh <sha>` with nothing on stdin. `--capture` does
   the same for capture as root, by hand, at an hour with no game on, exactly as before.

**GHCR is dropped.** Images travel from Homelab to the droplet directly, so no registry
credential exists anywhere in the path: not on the droplet (which never had one), not in
an Actions secret, not on Homelab. The image tag keeps its `ghcr.io/kombuchelada/…` shape
only because `deploy.sh` and `capture.sh` look the cached image up by that name; it is a
local tag, never pushed or pulled.

## Considered options

**Restart the runners and keep Actions.** It fixes the emails until the next time the
runners stop, and the hosted fallback stays broken until #241 is solved. It does nothing
about enforcement: on this plan a red Actions run is advisory everywhere except the deploy
job, so the gate would still be convention, plus a stack of moving parts (the probe, its
expiring token, the tailnet OAuth client, two systemd services in the `docker` group).

**Pay for GitHub Pro to get required checks.** It buys enforcement of a status on the
server, which is the one thing nothing local can give. It was not wanted for this, and it
would still need a runner to produce the status, which is the part that had failed.

**Keep GHCR, pushing from Homelab.** It keeps a registry-shaped rollback story, at the
price of a `write:packages` credential on Homelab and a read credential reaching the box
every deploy. Box to box needs neither, and the box's image cache already *was* the
rollback mechanism (`deploy.sh` keeps the running image and the two newest others).

## Consequences

**Enforcement is by convention plus the hook, and both have holes.** `gh pr merge` and
the merge button on the PR page merge on GitHub, where no local hook runs. `git push
--no-verify` skips the hook, and a clone that never ran `setup-hooks.sh` has none. A
checkout or worktree on a commit from before this ADR has no tracked hook to dispatch to;
the dispatcher then refuses its pushes to `main` rather than letting them through, and
`scripts/merge.sh`, which pushes from a fresh worktree of the merged tree, is how such work
lands. Anything that sets `core.hooksPath` again turns the dispatcher off, since git then
ignores `.git/hooks`; rerunning `setup-hooks.sh` unsets it. None of those can
be closed without a paid plan. What limits the damage is that `ship.sh` checks the status
itself, so a commit that reached `main` around the gate still cannot reach production
without a green `local/check` that ran the archive gate.

**The hook judges only the commit being pushed, not how `main` gets there.** A force-push
that rewinds `main` to an older commit with a green `local/check` is let through. That is
intended: rolling `main` back is putting a green commit on it, and the green is all the
hook promises.

**A shippable verdict needs the archive mirror, which is on Homelab.** A check run on a
machine without it posts `archive gate skipped`, which merges but does not ship. If Homelab
is down, nothing ships; `deploy.sh` by hand with an image already in the box's cache is the
break-glass path, as it always was.

**#241 is a known fragility.** `check.sh` passes only where the pinned MinIO image is
already in Docker's cache, which today means Homelab. A new machine, or a pruned cache,
fails the S3 tests until #241 is fixed.

**A merge is not a deploy, now for web too.** Nothing ships on push; someone runs
`ship.sh`. "On main" and "in production" can differ for web as they always could for
capture, so check `docker ps` on the droplet before assuming.

**A rollback needs a verdict on the older commit.** `ship.sh <older sha>` refuses a commit
with no `local/check`, and every commit before this ADR has none. Run `check.sh` on it
first, on Homelab; or, while its image is still in the box's cache, run `deploy.sh` on the
box by hand.

**Things outside the repo that only CI used are now dead weight**: the Actions secrets
`RUNNER_PROBE_TOKEN`, `TS_OAUTH_CLIENT_ID` and `TS_OAUTH_CLIENT_SECRET`, the fine-grained
PAT behind the first, the Tailscale OAuth client behind the other two, the `tag:ci` owner
and SSH rule in the tailnet policy, the runner registrations and services on Homelab, and
the GHCR packages. `deploy/README.md` § "Left over from GitHub CI" says where each lives. The
secrets, the PAT, the OAuth client, `tag:ci` and the runners were gone by 2026-11-16; only
the optional GHCR cleanup remains.
