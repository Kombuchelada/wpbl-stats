# Bringing the droplet up

Everything the site needs to serve `https://wpblstats.com` from the droplet: the stack
file, Caddy's config, and the template for the box's root-owned secrets. Why the topology
looks like this is [ADR-0002](../docs/adr/0002-one-droplet-under-compose-behind-cloudflare.md);
what follows is the procedure.

| File | What it is |
| --- | --- |
| `docker-compose.prod.yml` | The stack: Caddy, web, Postgres. The only published port is Caddy's 443. |
| `Caddyfile` | TLS termination with the Origin CA certificate, and the reverse proxy to web. |
| `wpbl.env.example` | Template for `/etc/wpbl/wpbl.env` — the box's secrets, filled in by hand. |
| `backup.env.example` | Template for `/etc/wpbl/backup.env` — the nightly dump's read-write Spaces key, root-only. |
| `deploy.sh` | One commit onto the box: checkout, load from cache, up, reload, health. What `scripts/ship.sh` runs, and what you run by hand. |
| `docker-compose.capture.yml` | Capture, alone, in a compose project of its own. Never shipped with web. |
| `capture.env.example` | Template for `/etc/wpbl/capture.env` — capture's read-write Spaces key and its dead-man's-switch URL, root-only. |
| `capture.sh` | One commit's capture onto the box, by hand, as root, at an hour with no game on. |
| `reconciliation.env.example` | Template for `/etc/wpbl/reconciliation.env` — the nightly reconciliation sweep's switch URL and window, root-only. |
| [`RECOVERY.md`](RECOVERY.md) | Where the dumps are and how to restore one. Read it before an emergency, not during. |
| [`MONITORING.md`](MONITORING.md) | What watches what, and the two accounts a human still has to create. |
| [`ANALYTICS.md`](ANALYTICS.md) | Who visits, and how we know: the origin access log, the nightly pull to Homelab, and what only Cloudflare can answer. |

Admin access is Tailscale SSH; there is no public port 22. The droplet's machine name is
`wpbl-stats`, but **it answers to `wpbl-stats-1`** — an earlier, since-deleted node holds
the unsuffixed DNS name, and Tailscale does not hand a name back. So `ssh
deploy@wpbl-stats` does not resolve and `ssh deploy@wpbl-stats-1` does, which is the name
`scripts/ship.sh` uses (`WPBL_SHIP_HOST` overrides it).

## Once, per box

The repository is public, so the box clones it over HTTPS and holds no GitHub identity
at all: there is no deploy key to generate, register or retire. (Until 2026-12-07 the
repository was private, and the box fetched with a read-only deploy key.)

```sh
ssh root@wpbl-stats-1

git clone https://github.com/Kombuchelada/wpbl-stats.git /opt/wpbl-stats

install -d -m 0700 /etc/wpbl /etc/wpbl/tls
install -m 0600 /dev/null /etc/wpbl/wpbl.env

# Where Caddy writes the access log (#62). Create it *before* the first compose up:
# left to itself, docker makes the bind-mount directory root:root 0755, Caddy writes
# 0640 files into it, and the nightly pull — which connects as `deploy` — can read
# none of them. Group-owned by wpbl is what makes that pull work without root SSH.
#
# 2750, not 0750 — the setgid bit is the whole trick and it is easy to leave off.
# Caddy runs as root and creates each log file root:root, so a directory that is
# merely group-owned by wpbl hands `deploy` a directory it can enter and files it
# cannot read. Setgid makes new files inherit the group instead. (Verified the hard
# way on 2026-08-08: the first deploy did exactly this.)
install -d -m 2750 -o root -g wpbl /var/log/wpbl/caddy
```

**The checkout survives (#42).** The box never builds — the
image arrives already built (§ "Every deploy") — but it still needs
`deploy/docker-compose.prod.yml`, the `Caddyfile`, and `deploy.sh` from *the commit the
image was built from* — and the alternative, shipping those three files down the deploy
connection, would mean the deployer writes files onto the box and the box's stack has no
single reviewable source. The checkout belongs to the `deploy` user, and fetching a
public repository needs no credential.

Fill `/etc/wpbl/wpbl.env` in from `wpbl.env.example`, reading the values off
`terraform output` on the machine Terraform runs on. That copy is a human step on
purpose: no DigitalOcean, Cloudflare or Terraform Cloud token ever lands on the droplet,
so a compromise of the box cannot reach the infrastructure that built it.

Then the origin certificate, which Caddy serves and Cloudflare's edge verifies:

```sh
# on the Terraform machine
terraform -chdir=terraform output -raw origin_certificate  # → /etc/wpbl/tls/origin.crt
terraform -chdir=terraform output -raw origin_private_key  # → /etc/wpbl/tls/origin.key

# on the droplet
chmod 0600 /etc/wpbl/tls/origin.key
```

That certificate exists as of cutover (#46, 2026-08-05) and is good until 2041, so
rebuilding a box is now a copy of two outputs rather than a sequencing problem. It was
not always so, and the reason is worth keeping: Cloudflare will not issue an origin
certificate for a zone it has never activated, so `origin_certificate` did not exist as
an output until the nameservers moved. Caddy will not start without a certificate at all,
so until then the box ran a self-signed stand-in, generated on the droplet and labelled
as one. If you ever need that stand-in again — a new zone, a rebuilt box before its
zone is active — it is:

```sh
openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -nodes \
  -keyout /etc/wpbl/tls/origin.key -out /etc/wpbl/tls/origin.crt \
  -days 90 -subj "/CN=wpblstats.com" \
  -addext "subjectAltName=DNS:wpblstats.com,DNS:*.wpblstats.com"
chmod 0600 /etc/wpbl/tls/origin.key
```

The zone is at Full (strict), which rejects that stand-in — deliberately. It meant the
window between the nameservers moving and the real certificate landing was a window where
the site was down rather than one where it was quietly served over unverified TLS.

**That window was about thirteen minutes on 2026-08-05, and almost none of it was the
certificate.** Measured from the first observation after the switch (05:33:53 UTC) to the
first public `200` (05:47:03 UTC). Every time in this file is **UTC**, which is what the
droplet runs on; Homelab runs `America/Los_Angeles`, so the same evening is the 4th there,
and a date that looks a day out between two documents is usually this and not an error:

| | |
| --- | --- |
| Cloudflare had not yet noticed the delegation | ~11.5 min, ended by `activation_check` |
| Issuing, staging, verifying and installing the certificate, and restarting Caddy | ~1 min |
| Cloudflare's own Universal SSL at `pending_validation` | ~2 min |

The lesson for the next cutover is that the origin certificate — the part that looks like
the risk, and the part this ticket was sequenced around — was the fastest step of the
three. The two slow parts both belonged to Cloudflare, and only one of them can be
hurried. There was no traffic yet for any of it to cost anything.

**Verify the pair before restarting Caddy**, because a mismatched key and certificate is a
site that does not come back rather than a site that warns:

```sh
openssl x509 -in /etc/wpbl/tls/origin.crt -noout -pubkey | openssl sha256
openssl pkey  -in /etc/wpbl/tls/origin.key -pubout | openssl sha256   # same digest
```

## Every deploy

A deploy is one command, run on Homelab from a clean checkout:

```sh
./scripts/ship.sh            # origin/main, after a fetch
./scripts/ship.sh <sha>      # any commit on origin/main
```

Nothing deploys on its own. A merge to `main` is not a deploy; `ship.sh` is
([ADR-0013](../docs/adr/0013-ci-is-local-and-github-only-records-the-verdict.md) — until 2026-11 a GitHub Actions workflow did
this on every push, and the reasons it stopped are there). It refuses, before Docker or SSH
is touched, unless the commit is on `origin/main` and has a green `local/check` commit
status that ran the archive gate — the status [`scripts/check.sh`](../scripts/check.sh)
posts (§ "The gate", below). Then it builds the web image from that exact commit in a
throwaway worktree, sends it to the droplet with `docker save | gzip | ssh deploy@wpbl-stats-1
'gunzip | docker load'`, and runs `deploy.sh <sha>` there over `ssh -n` with nothing on
stdin.

What actually happens on the box is [`deploy.sh`](deploy.sh), and it takes a **commit**,
not an image:

```sh
/opt/wpbl-stats/deploy/deploy.sh <commit-sha>
```

One argument names both halves of a deploy — the image built from that commit
(`ghcr.io/kombuchelada/wpbl-stats/web:sha-<commit>`, a local tag only: the name keeps its
registry shape because that is what the box looks it up by, and nothing is pushed or
pulled) and the stack file and `Caddyfile` from the same commit. They cannot drift apart,
and a rollback is the same one command with an older commit. In order it checks the commit
out (discarding anything edited on the box), tries a pull and, with no token and no login,
falls back to the image `ship.sh` just loaded, brings the stack up, reloads Caddy if the
`Caddyfile` changed, and waits for web's healthcheck to pass before reporting success.

Four things it deliberately does not do:

- **It never passes `--remove-orphans`.** Capture is outside this stack file precisely so
  that a web deploy cannot touch it (ADR-0003); that flag is the one that would reach out
  and stop it mid-game.
- **It never builds.** The image is the one built from the commit that passed the gate. A
  build on the box would overwrite that tag with something that did not.
- **It never pulls `caddy`.** `caddy:2-alpine` is a moving tag, so pulling it on every
  deploy would make a routine web deploy a coin-flip upgrade of the box's TLS terminator.
  Caddy moves when someone decides it moves. Its *config* is another matter: a changed
  `Caddyfile` is reloaded, which is zero-downtime and validates first, so a broken one
  fails the deploy instead of taking the site's only door off its hinges.
- **It never runs twice at once.** It takes a `flock`, so a second deploy started while
  one is running is refused rather than interleaved — two `compose up`s racing each
  other's health wait can leave the box on the older image with both reporting success.

`WPBL_WEB_IMAGE` in `/etc/wpbl/wpbl.env` has no effect on a deploy, and the script says so
when it finds one: the environment beats `--env-file` for `${...}` substitution, so the
image being deployed wins. That is the right way round — the deploy decides — but it means
a value in that file is silently dead rather than wrong, which is worth knowing before
editing it and expecting something to happen.

`--env-file` is load-bearing and is not the same thing as the `env_file:` inside the
stack file: the flag feeds `${...}` substitution (Postgres' password and the web host's
connection string), the key inside puts variables into the web container. Leave the flag
off and compose refuses to start rather than quietly starting a stack whose database
password and connection string disagree.

### Rolling back

Two actions exist and both are single ones. Prefer the first:

1. **Ship the last good commit again**: `./scripts/ship.sh <previous-commit-sha>`. It
   rebuilds that commit's image and replays it. The gate applies to a rollback too, so the
   commit needs a green `local/check` that ran the archive gate; every commit shipped since
   ADR-0013 has one, and an older commit gets one from `./scripts/check.sh` run on it, on
   Homelab.
2. **On the box, from the cache**, when the image is still there — the faster path, and
   the one that needs nothing but SSH:
   ```sh
   ssh -n deploy@wpbl-stats-1 /opt/wpbl-stats/deploy/deploy.sh <previous-commit-sha>
   ```
   `-n` because without it ssh hands your terminal to the script as the stdin it reads a
   registry token from. Each deploy sweeps all but the image it deployed and the two newest
   others, so this reaches back two deploys. Further than that, the script says the image
   is not in the cache; use the first path.

Either way, only commits that have `deploy/deploy.sh` in them can be deployed — the box
runs the script from the checkout it moves to. That is every commit since #42.

### The gate

[`scripts/check.sh`](../scripts/check.sh) runs on a clean checkout's HEAD — refusing a dirty
tree, so the verdict belongs to a commit — and posts that verdict to GitHub as a **commit
status** under the context `local/check`. A status shows on the PR page, so a PR still carries a check; it just comes from a
local run. The repository is public, so so is every status:

```sh
./scripts/check.sh                 # the gate
./scripts/check.sh --few-cores     # the suite on two cores, under local/few-cores
```

It runs the full suite on the committed fixtures, then — where the archive mirror is on
disk, which is the homelab's clone (named by `git config wpbl.archiveGate`, or for one run by
`WPBL_ARCHIVE_DIR`) —
the **archive gate**: ReconciliationTests re-deriving the last snapshot of every archived
game (#18) rather than the handful of committed fixtures — last, because a final boxscore
settles in stages over the following minutes and the snapshots inside that window carry
provider errors already withdrawn (api-recon caveat 30). Its description says what ran:
`homelab · 990 tests · archive gate 259`, or `… · archive gate skipped` on a machine
without the mirror. It opens with a role, never a hostname: `homelab` only on the clone
with `wpbl.archiveGate` set, `dev` anywhere else. A green that skipped the gate can merge
but cannot ship, and neither can a gate run under `dev`, which compared the build to a copy
the nightly pull does not keep current.

Setting up the homelab's clone means two pieces of local config, neither of them committed:
`git config wpbl.archiveGate <the mirror>` for the gate, and `WPBL_DATA_ROOT` in `.env`
for the nightly scripts, which keep their data under it. An archive
named by `WPBL_ARCHIVE_DIR` and then not found **fails the run** rather than quietly
falling back to the fixtures, and a run that counted zero tests fails too: `dotnet test`
exits 0 when a filter matches nothing, so a renamed ReconciliationTests would otherwise
turn the gate into a green that checked nothing.

`--few-cores` is the old hosted canary, brought home. The harness race fixed in d2235dd
passed on Homelab's 32 cores every time for a day and failed on a two-core runner
immediately; this pins the suite to two cores with `taskset` and posts under
`local/few-cores`, never `local/check`, so its green can never stand in for the gate's.
Nothing runs it on a timer.

**`check.sh` passes only where the pinned MinIO image is already cached** (#241): Docker
Hub no longer serves `minio/minio:RELEASE.2025-09-07T16-13-09Z`, and Homelab has it. That
is a known fragility, not a feature.

Three things put that verdict in the way of `main` and production:

- **`.githooks/pre-push`** refuses a push to `refs/heads/main` unless the pushed commit has
  a green `local/check` — one that ran the archive gate, when pushed from a machine that
  has the mirror. Other refs pass untouched. Turn it on once per clone with
  `./scripts/setup-hooks.sh`.
- **`scripts/merge.sh <pr>...`** is the way onto `main`: it merges each PR in order in a
  temporary worktree (stack-aware, with GitHub's own merge-commit message), runs
  `check.sh` on each merge commit, retargets stacked PRs, and pushes through the hook.
  GitHub marks each PR merged when its commits land. `--dry-run` does everything but the
  retarget and the push.
- **`scripts/ship.sh`**, above, reads the status itself.

What none of this can stop: **`gh pr merge`** and the PR page's merge button merge on
GitHub, where no local hook runs, and **`git push --no-verify`** skips the hook. Branch
protection would close both and is `403 Upgrade to GitHub Pro` on this repository, so
enforcement is convention plus the hook. `ship.sh` checking the status on its own is what
keeps a commit that reached `main` around the gate from reaching production.

### Left over from GitHub CI

Nothing in the repository uses any of these any more. Each is safe to remove, and removing
it is a step outside the repo:

- **The self-hosted runners on Homelab** (`homelab`, `homelab-2`: services
  `actions.runner.Kombuchelada-wpbl-stats.homelab{,-2}.service` under
  `/opt/actions-runner{,-2}`, run by a `github-runner` user in the `docker` group): removed
  2026-11-16 by a one-off script since deleted. Units, directories, the user and both
  registrations are gone.
- **Actions secrets** `RUNNER_PROBE_TOKEN`, `TS_OAUTH_CLIENT_ID`, `TS_OAUTH_CLIENT_SECRET`:
  deleted 2026-11-15 (`gh secret delete <name>`); `gh secret list` should print nothing.
- **The fine-grained PAT behind `RUNNER_PROBE_TOKEN`** ("wpbl-stats runner probe",
  Administration: Read on this repository): deleted 2026-11-16 at GitHub → Settings →
  Developer settings → Fine-grained tokens. Deleting the secret had not revoked it.
- **The Tailscale OAuth client** behind `TS_OAUTH_CLIENT_ID`/`_SECRET` (scope `auth_keys`,
  tag `tag:ci`): revoked 2026-11-16 through the Tailscale API.
- **`tag:ci` in the tailnet policy**: removed 2026-11-16, both its `tagOwners` entry and the
  SSH rule that granted it the `deploy` user. No device still wore the tag. The
  `autogroup:member` → `tag:wpbl` rule stays: it is the one Homelab's `ship.sh`, and every
  hand-run SSH to the box, goes through. The policy from before and after the change is
  kept outside the repo, in `~/re-work/wpbl-stats/tailnet/` on Homelab.
- **The GHCR packages** `wpbl-stats/web` and `wpbl-stats/capture` (297 versions each): deleted
  2026-11-16. GitHub can restore a deleted package for 30 days (profile → Packages).
- **The `read:packages` and `delete:packages` scopes on your `gh` login**, added to delete
  those packages: `gh auth refresh -h github.com --remove-scopes read:packages,delete:packages`
  drops them.

### The box holds no registry credential

Nothing on the droplet can log in to GHCR, and now nothing needs to: images arrive by
`docker load`, already built, and the box looks them up by tag in its own cache. There is
no registry credential anywhere in the deploy path — not on the box, not on Homelab, not
in a secret.

`deploy.sh` and `capture.sh` still read a registry token from stdin when one is piped in,
log in for the length of the pull, and log out from a trap. That branch was CI's (each run
piped in its own short-lived `GITHUB_TOKEN`); it is kept, unused, rather than changing the
scripts' logic in the same pass that moved CI. Since the GHCR packages were deleted
(2026-11-16) it has nothing left to pull, so an image missing from the box's cache is a
`ship.sh`, never a token. It is also why `ssh -n` matters: without it ssh hands your
terminal to the script as the stdin it reads that token from.

The cost of a box that cannot fetch an image by itself is that **a rollback is one action
on the box only while the older image is still cached there** — the last two deploys
(the disk was otherwise filling at ~0.7 GiB/day). A hand-run `docker image prune -a` takes
every rollback target at once. Past that, a rollback is a `ship.sh`, which rebuilds.

### Deploys run as `deploy`, not root

`ship.sh` connects as the `deploy` user (#42), which owns `/opt/wpbl-stats`, sits in the
`docker` group, and reads `/etc/wpbl/wpbl.env` through the `wpbl` group — the file stays
`0640 root:wpbl`. It cannot read `/etc/wpbl/tls`, so the origin private key is outside
the blast radius of a compromised deploy. The box holds no GitHub credential at all.

Be clear-eyed about what that separation is worth: **membership of the `docker` group is
root-equivalent**, because anyone who can reach the daemon can mount the host filesystem
into a privileged container. `deploy` buys a distinct auditable identity, no root login
for routine deploys, and no access to the origin key — not a boundary that contains a
compromised deploy. Closing that gap means a sudo-scoped wrapper around the exact compose
commands, tracked in #50.

## Capture, which is not in that stack file and is not deployed by any of the above

Capture holds the websocket a live game's frames arrive on, and those frames exist nowhere
else — a restart loses whatever arrives while it is down
([ADR-0003](../docs/adr/0003-capture-ingest-boundary-and-a-canonical-bucket.md)). So it is
kept out of every automatic path: not in `docker-compose.prod.yml`, not in a profile of it,
but in `docker-compose.capture.yml` under a compose project of its own, `wpbl-capture`. A
web deploy cannot name it, and `--remove-orphans` — the flag that would reach out and stop
it mid-game — cannot see it.

Once, per box:

```sh
ssh root@wpbl-stats-1
install -m 0600 /dev/null /etc/wpbl/capture.env    # then fill it in from capture.env.example
mkdir -p /var/lib/wpbl/archive                     # the working copy; the bucket is canonical
```

Then, at an hour with no game on, on Homelab:

```sh
./scripts/ship.sh --capture [<sha>]
```

It is the web ship with the other image: the same gate (on `origin/main`, a green
`local/check` that ran the archive gate), the capture image built from that commit and
loaded with `docker save | ssh docker load`, and then `capture.sh <sha>` run over SSH as
**root**, not the `deploy` user: `/etc/wpbl/capture.env` is 0600 and holds the read-write
Spaces key, which is exactly the credential the deploy identity should not be able to
read. The script refuses to restart capture while the schedule says a game is in progress
(`FORCE=1` overrides, and says what it costs), materialises the stack file from the commit
without moving the shared checkout, finds the loaded image in the box's cache, and brings
it up. `ssh -n root@wpbl-stats-1 /opt/wpbl-stats/deploy/capture.sh <sha>` alone is the
rollback while an older capture image is still cached.

Three things follow from this arrangement, and all three are the point:

- **"Deployed" and "on main" are different claims, and for capture the gap is routine.**
  Its image is installed by a human between games, so it can lag main — and the web
  deploy — by days. Check what is actually running:
  `cat /var/lib/wpbl/capture-deploy/commit`.
- **Nothing brings capture back on its own after a box reboot.** `restart: unless-stopped`
  covers a crash and a daemon restart, but a container that was never started is not one
  Docker restores. The dead-man's switch is what makes that forgetting survivable.
- **The switch is the only thing watching it.** There is no healthcheck, because from
  inside the container a capture recording nothing looks exactly like a healthy one. See
  [MONITORING.md](MONITORING.md).

Stopping it is equally deliberate — and equally a thing to do between games:

```sh
ssh root@wpbl-stats-1 'docker compose -p wpbl-capture stop'
```

Whether the port records what `capture.py` records is a separate question with its own
apparatus: [docs/capture-side-by-side.md](../docs/capture-side-by-side.md).

## Verifying the edge

The zone is live, so this is plain DNS now — no hosts override. Run it after anything that
touches Caddy, the certificate, the firewall or the zone:

```sh
# the schedule page, which is the site's front page, through the edge
curl -sSi https://wpblstats.com/ | head -20

# a WebSocket upgrade over the same path. NOT YET MEANINGFUL: the site registers
# AddRazorComponents() with no interactive server components, so /_blazor is not
# mapped and the honest answer is 404 -- which still proves Caddy proxied to web and
# web replied, but proves nothing about upgrades. Expect 101 only once interactive
# components land; until then a 404 is a pass and a 502 is the failure to watch for.
curl -sSi --http1.1 \
  -H "Connection: Upgrade" -H "Upgrade: websocket" -H "Sec-WebSocket-Version: 13" \
  -H "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==" https://wpblstats.com/_blazor

# and the origin's own address, from a machine that is not Cloudflare: no answer at all
curl -sS --max-time 10 https://<droplet-ip>/
```

What those prove, and nothing less counts:

- the page renders **through** Cloudflare — `cf-ray` in the response headers, not just a 200;
- the origin certificate satisfies Full (strict), which a Full-but-not-strict zone would hide;
- the request reaches web through both proxy hops and web answers it (see the caveat above:
  that it is an *upgrade* is not yet what makes it pass, because there is nothing to upgrade to);
- the direct-to-origin request times out, because the firewall admits Cloudflare's ranges alone.

**Two certificates terminate this site and they fail differently.** The Origin CA one is
ours, lives on the box, and is what Full (strict) verifies; a problem with it shows up as
a **526** from the edge. The visitor-facing one is Cloudflare's Universal SSL, which we
neither hold nor renew; a problem with it shows up earlier than HTTP, as a **TLS handshake
failure** with no status code at all. At cutover the second one sat at
`pending_validation` for about two minutes after the zone went active, which looks exactly
like a broken origin and is not:

```sh
curl -sS -H "Authorization: Bearer $TF_VAR_cloudflare_api_token" \
  "https://api.cloudflare.com/client/v4/zones/<zone-id>/ssl/certificate_packs?status=all"
```

Also worth knowing for the next zone: Cloudflare does not re-check delegation promptly on
its own. `.com` was handing out Cloudflare's nameservers, and public resolvers agreed, for
a good ten minutes while the zone still read `pending`. `PUT /zones/<zone-id>/activation_check`
takes it to `active` in about a minute.

## A live game day

The site went public on 2026-08-05, between the second game of the season and the third
(Boston at Los Angeles, first pitch 23:30 UTC). What to know before sitting through one.

**Two recorders are running, and that is the arrangement, not a leftover.** `capture.py`
on Homelab and .NET capture on the droplet both hold the websocket for a live game. They
write to different places — Homelab's local disk, and the canonical bucket — so they
cannot collide, and only the droplet's copy reaches the site. Frames exist nowhere but
the recorder that caught them, so while the port is unproven across real games the second
recorder is what makes a bug in it cost a wrong page for an afternoon instead of a game
that is simply gone. Retiring `capture.py` is #54, and it waits on #52's evidence.

**The site trails the game by up to two minutes, by design.** Capture syncs to the bucket
every 60 seconds and ingest polls it every 60 seconds (`Archive:PollSeconds`), so a play
reaches a page after both. Pages are cached until an ingest actually changes data, so a
quiet minute costs nothing and a scoring minute invalidates everything at once.

**Do not deploy capture during a game.** `capture.sh` refuses, and the refusal is the
feature — a restart loses whatever arrives while it is down. A *web* deploy is safe at any
time: capture is in a compose project of its own and nothing in the web path can name it.
Also do not run a full replay during a game; it pegs both vCPUs, which is why the CPU
alert sits at 30 minutes rather than 5.

**What to watch, and what not to.** The capture dead-man's switch is the fastest alert in
the system and still has an honest latency of up to 15 minutes; the uptime monitor's is up
to about 10. Neither will tell you about a socket that is open but silent, which capture
handles by reconnecting itself rather than by paging anyone. All three latencies and the
reasoning behind them are in [MONITORING.md](MONITORING.md) — read it before the game, not
during.

**If something is wrong with the site itself**, roll back rather than debug forward — run
`deploy.sh` on the box with the last good commit, or `./scripts/ship.sh <that sha>` from
Homelab (§ "Rolling back"). The database is not in the blast radius of a web
deploy, and if it ever is, the Archive is canonical and a replay rebuilds it: about four
minutes for the 5,246 objects the bucket held on 2026-08-05, and the bucket grows every
day of the season, so treat that as a rate rather than a promise
([RECOVERY.md](RECOVERY.md)).

## Backups, and the alarms

The database is dumped to the bucket nightly and the box watches itself for the two
resource failures that kill capture silently. The whole picture — including the dead-man's
switches and the uptime monitor — is [MONITORING.md](MONITORING.md);
restoring is [RECOVERY.md](RECOVERY.md). What is on the box:

```sh
# root's crontab, installed once
0 3 * * * /opt/wpbl-stats/scripts/pg-backup.sh >> /var/log/wpbl-pg-backup.log 2>&1
```

- **`rclone` is a box dependency and is not in `cloud-init`.** `apt-get install -y rclone`
  after building a droplet, or the backup runs and fails nightly. It is not in the
  bootstrap template because that template only ever runs at first boot and editing it
  cannot touch a running box — so a dependency added there would be a dependency the next
  operator believes is installed and is not.
- **`/etc/wpbl/backup.env` is root-only, 0600, and separate from `wpbl.env`.** It carries
  the read-write Spaces key. `wpbl.env` is group-readable by the deploy user, which is
  exactly why the write credential is not in it.
- **Retention belongs to the bucket, not the script.** A 14-day lifecycle rule on the
  `backups/` prefix does the deleting (`terraform/spaces.tf`). Nothing in `scripts/`
  deletes anything from the bucket, in either direction.
- **Run the drill after touching any of it:** `/opt/wpbl-stats/scripts/pg-restore-drill.sh`
  restores the latest dump into a scratch database and renders pages from it. It refuses
  to touch the live database, so it is safe while the site is serving.

## Rotating the Spaces keys

The three scoped keys in `terraform/spaces.tf` are rotated by replacing them in Terraform
and carrying the new values by hand, the same way they arrived. Do it between games:
capture restarts.

```sh
# on the Terraform machine
terraform -chdir=terraform apply \
  -replace=digitalocean_spaces_key.capture \
  -replace=digitalocean_spaces_key.ingest \
  -replace=digitalocean_spaces_key.homelab
./scripts/tf-sync.sh                    # rewrites the managed block in .env
```

Then, on the droplet as root, put the new values into the three files that hold them, and
recreate the two containers that read them:

| Key | File | Variables |
|---|---|---|
| ingest | `/etc/wpbl/wpbl.env` | `Archive__AccessKey`, `Archive__SecretKey` |
| capture | `/etc/wpbl/capture.env` | `Archive__AccessKey`, `Archive__SecretKey` |
| capture | `/etc/wpbl/backup.env` | `CAPTURE_SPACES_ACCESS_KEY_ID`, `CAPTURE_SPACES_SECRET_KEY` |
| homelab | the homelab's `.env` only | `HOMELAB_SPACES_*` (tf-sync writes it there when the homelab is the Terraform machine) |

```sh
WPBL_WEB_IMAGE=$(docker inspect -f '{{.Config.Image}}' wpbl-web-1) \
  docker compose --env-file /etc/wpbl/wpbl.env -f /opt/wpbl-stats/deploy/docker-compose.prod.yml \
  up -d --no-deps --force-recreate web
WPBL_CAPTURE_IMAGE=$(docker inspect -f '{{.Config.Image}}' wpbl-capture-capture-1) \
  docker compose --env-file /etc/wpbl/capture.env -f /var/lib/wpbl/capture-deploy/docker-compose.capture.yml \
  up -d --force-recreate
```

- **Pin the image you are already running.** The stack files take the image from
  `WPBL_WEB_IMAGE` / `WPBL_CAPTURE_IMAGE`, which only `deploy.sh` and `capture.sh` set.
  Without it, web falls back to `wpbl-web:local` and capture refuses to start. A key
  rotation should not also be a deploy.
- **Prove each key before trusting it:** the site answers and `docker logs wpbl-web-1`
  shows no access-denied errors; capture's log shows its sync ledger loading; one manual
  run of `pg-backup.sh` writes a dump; one run of `scripts/archive-pull.sh` on the homelab
  verifies.
- **When Terraform cannot run** (its state backend is down, as during the HCP Terraform
  outage of December 2026), make interim keys with the same grants in the DigitalOcean
  console, swap them in as above, and delete the old ones. When Terraform is back, its plan
  shows the three keys as deleted and recreates them: run tf-sync, swap once more, and
  delete the interim keys. Do not run tf-sync before then; it would write the dead keys.

## Reboot

```sh
reboot
# then, once it answers again
docker compose --env-file /etc/wpbl/wpbl.env -f deploy/docker-compose.prod.yml ps
```

Every service is `restart: unless-stopped` with a healthcheck, so the stack should come
back without being asked. Docker's own service is enabled by the packaging; if the stack
does not return, that is the first thing to check.
