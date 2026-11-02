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
| `deploy.sh` | One commit onto the box: checkout, pull, up, reload, health. What CI runs, and what you run by hand. |
| `docker-compose.capture.yml` | Capture, alone, in a compose project of its own. Never deployed by CI. |
| `capture.env.example` | Template for `/etc/wpbl/capture.env` — capture's read-write Spaces key and its dead-man's-switch URL, root-only. |
| `capture.sh` | One commit's capture onto the box, by hand, as root, at an hour with no game on. |
| `reconciliation.env.example` | Template for `/etc/wpbl/reconciliation.env` — the nightly reconciliation sweep's switch URL and window, root-only. |
| [`RECOVERY.md`](RECOVERY.md) | Where the dumps are and how to restore one. Read it before an emergency, not during. |
| [`MONITORING.md`](MONITORING.md) | What watches what, and the two accounts a human still has to create. |
| [`ANALYTICS.md`](ANALYTICS.md) | Who visits, and how we know: the origin access log, the nightly pull to Homelab, and what only Cloudflare can answer. |

Admin access is Tailscale SSH; there is no public port 22. The droplet's machine name is
`wpbl-stats`, but **it answers to `wpbl-stats-1`** — an earlier, since-deleted node holds
the unsuffixed DNS name, and Tailscale does not hand a name back. So `ssh
deploy@wpbl-stats` does not resolve and `ssh deploy@wpbl-stats-1` does. CI sidesteps this
by looking the droplet up in the tailnet peer list, which carries the machine name and
never touches a resolver.

## Once, per box

The repository is private, so the box needs an identity of its own before it can clone.
A **read-only deploy key** is the narrowest one available: it is scoped to this
repository alone, cannot push, and the private half is generated on the droplet and
never leaves it — so it is not a copy of anything that also opens another door.

```sh
ssh root@wpbl-stats-1

ssh-keygen -t ed25519 -N "" -C "wpbl-stats droplet deploy key" -f /root/.ssh/id_ed25519_deploy
cat /root/.ssh/id_ed25519_deploy.pub

cat >> /root/.ssh/config <<'EOF'
Host github.com
  IdentityFile /root/.ssh/id_ed25519_deploy
  IdentitiesOnly yes
EOF
ssh-keyscan -t ed25519 github.com >> /root/.ssh/known_hosts
```

Register that public key — **read-only**, which is the default and is the point — from
the machine holding `gh` credentials, then clone over SSH rather than HTTPS:

```sh
# on your own machine
gh repo deploy-key add <the .pub file> --title "wpbl-stats droplet (read-only)"

# back on the droplet
git clone git@github.com:Kombuchelada/wpbl-stats /opt/wpbl-stats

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

Replacing the droplet means the old key is dead weight: `gh repo deploy-key list` and
`gh repo deploy-key delete <id>` retire it.

**The checkout survives CI (#42), and so the deploy key does.** Once images come from
GHCR the box no longer builds, but it still needs `deploy/docker-compose.prod.yml`, the
`Caddyfile`, and `deploy.sh` from *the commit the image was built from* — and the
alternative, shipping those three files down the deploy connection, would mean CI writes
files onto the box and the box's stack has no single reviewable source. A read-only key
that can fetch one private repository is a smaller thing to hold than that. The deploy
key moved to `/home/deploy/.ssh` with the `deploy` user; root no longer carries a GitHub
identity.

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

Nobody types anything. A push to `main` runs the tests, and if they pass, builds both
images, pushes them to GHCR, and deploys web onto the droplet
([`.github/workflows/ci.yml`](../.github/workflows/ci.yml)). Watch one with
`gh run watch`.

What actually happens on the box is [`deploy.sh`](deploy.sh), and it takes a **commit**,
not an image:

```sh
/opt/wpbl-stats/deploy/deploy.sh <commit-sha>
```

One argument names both halves of a deploy — the image CI built from that commit
(`ghcr.io/kombuchelada/wpbl-stats/web:sha-<commit>`) and the stack file and `Caddyfile`
from the same commit. They cannot drift apart, and a rollback is the same one command
with an older commit. In order it checks the commit out (discarding anything edited on
the box), pulls, brings the stack up, reloads Caddy if the `Caddyfile` changed, and waits
for web's healthcheck to pass before reporting success.

Four things it deliberately does not do:

- **It never passes `--remove-orphans`.** Capture is outside this stack file precisely so
  that a web deploy cannot touch it (ADR-0003); that flag is the one that would reach out
  and stop it mid-game.
- **It never builds.** The image is the one that passed CI. A build on the box would
  overwrite that tag with something that did not.
- **It never pulls `caddy`.** `caddy:2-alpine` is a moving tag, so pulling it on every
  deploy would make a routine web deploy a coin-flip upgrade of the box's TLS terminator.
  Caddy moves when someone decides it moves. Its *config* is another matter: a changed
  `Caddyfile` is reloaded, which is zero-downtime and validates first, so a broken one
  fails the deploy instead of taking the site's only door off its hinges.
- **It never runs twice at once.** It takes a `flock`, so a hand-run deploy during a CI
  one is refused rather than interleaved — two `compose up`s racing each other's health
  wait can leave the box on the older image with both reporting success.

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

1. **Re-run the last good deploy from the Actions UI.** It replays that commit — same
   image tag, same stack file — with a fresh tailnet node and a fresh registry token.
2. **From your own machine**, if Actions is unavailable:
   ```sh
   ssh -n deploy@wpbl-stats-1 /opt/wpbl-stats/deploy/deploy.sh <previous-commit-sha>
   ```
   `-n` because without it ssh hands your terminal to the script as the stdin it reads a
   registry token from. With no token this works only while that image is still in the
   box's local cache — and the deploy script itself now bounds that: each deploy sweeps
   all but the image it deployed and the two newest others, so a token-less rollback
   reaches back two deploys. Further than that, the script says so and tells you the
   break-glass login below.

Both paths only reach back as far as the first commit CI deployed. Older than that there
is no published image to pull and no `deploy.sh` in the checkout to run — recovering to
one of those is building it by hand, not a rollback.

### Which machine a run lands on

Every push starts with a `pick` job on a hosted runner that asks GitHub whether Homelab's
self-hosted runner is online, and every later job takes its `runs-on` from the answer
(issue #51). Homelab is preferred for two reasons and neither is money — this repo's
Actions minutes run at a few percent of the free allowance:

- **The reconciliation suite can see the whole archive.** Homelab holds the nightly mirror
  of the bucket on local disk, so a `reconcile-archive` job re-derives the last snapshot of
  every archived game rather than the handful of committed fixtures (#18) — last, because a
  final boxscore settles in stages over the following minutes and the snapshots inside that
  window carry provider errors already withdrawn (api-recon caveat 30). It exists only on runs that
  landed there, and it is pointed at the archive by `WPBL_ARCHIVE_DIR`. An archive named
  and then not found **fails that job** rather than quietly falling back to the fixtures.
- **Speed**, from warm NuGet and Docker caches and 32 cores.

The probe exists because GitHub has none of this natively. `runs-on` is static, and a job
naming an offline self-hosted runner **queues indefinitely** rather than rerouting — no
failure, no annotation, no `timeout-minutes`, because queue time is not run time. So the
choice is made first, on iron that is always there, and every way the probe can fail lands
on `ubuntu-latest`. `CiPolicyTests` asserts that, and asserts no job names the runner
inline.

Two things the arrangement does not buy, and one it costs:

- **It is not outage insurance.** Webhooks, run creation, scheduling and token minting are
  GitHub's regardless of whose iron executes the job; during the 2026-08-06 Actions outage
  a Homelab runner would have idled while nothing was dispatched. The outage path is still
  the by-hand deploy above.
- **It does not cover few-core races.** The harness race fixed in d2235dd passed on
  Homelab's 32 cores every time for a day and failed on a two-core hosted runner
  immediately. That coverage moved to a run on `ubuntu-latest`
  ([`canary.yml`](../.github/workflows/canary.yml)), which doubles as the check that the
  hosted fallback still works. It is manual-only (`gh workflow run canary.yml`): the repo is
  private, so nothing runs on a timer, and nothing covers either thing unless someone
  starts it.
- **The probe can be right and then wrong.** Homelab can pass the probe and go offline
  before the job is picked up, and the run then queues. It is a manual cancel, not a
  silent one — the run sits visibly in the Actions list — and it is rare enough that a
  watchdog job costs more than it saves. The exception is the deploy, where the window
  would be minutes wide and the failure quiet: `publish` takes that long, and by the end
  of it the images are pushed, so a deploy queued against a runner that has gone away
  means the registry says the commit shipped while the droplet still serves the old one.
  So the deploy asks again — a second `repick` job immediately before it, for another
  fifteen seconds.

`publish` stays hosted whoever ran the tests: its build cache is GitHub's either way, so
Homelab wins nothing on the build and pays for the push — a fresh image layer to GHCR over
a domestic upstream link is minutes where a datacentre runner takes seconds.

**There are two runner services on the box, not one.** A runner executes one job at a
time, so with a single listener `test` and `reconcile-archive` — which need nothing from
each other — ran back to back: ~26s of a ~218s run, measured on run 31636823599 (#91).
Two listeners let them overlap. They are `homelab` and `homelab-2`, in
`/opt/actions-runner` and `/opt/actions-runner-2`, carrying **the same label** on purpose:
the probe asks whether any online runner has `homelab` and then sends jobs to that label,
so a second one adds capacity only by being indistinguishable from the first. They share
the Docker daemon, which is what Testcontainers uses — random host ports, per-run
container names, the same arrangement as two suites running on one developer's machine —
and they share `$HOME`, and therefore the NuGet cache, because both services run as the
same user. Each keeps its own work directory and tool cache, so each downloads the .NET
SDK once.

**Installing, replacing or removing the runners** is [`scripts/homelab-runner.sh`](../scripts/homelab-runner.sh),
run on Homelab as yourself (it elevates where it must, and needs your `gh` login for the
registration token):

```sh
./scripts/homelab-runner.sh install    # first time, and to upgrade
./scripts/homelab-runner.sh status     # what systemd and GitHub each think
./scripts/homelab-runner.sh remove     # deregister and delete everything

WPBL_RUNNER_COUNT=3 ./scripts/homelab-runner.sh install   # more of them
WPBL_RUNNER_COUNT=1 ./scripts/homelab-runner.sh install   # back to one
```

`WPBL_RUNNER_COUNT` defaults to 2, and an install is how it changes in either direction —
lowering it takes the extra instances down, registration and unit and directory, rather
than leaving a listener nothing maintains. Instance 1 keeps the plain `homelab` name and
the original directory, so an install over the older single-runner arrangement upgrades it
in place.

They run as a dedicated `github-runner` user in the `docker` group, with no sudo and no
`CPUQuota`. Not your own account: that home is an encrypted mount that only exists while
you are logged in, and a service living there would die at logout and take CI with it. The
`docker` group is root on that box by another name — which is the honest cost of running a
CI runner at home, and the reason the runner is a user of its own with nothing else on it.

Removing them needs no coordination with anything: the next push probes, gets no runner,
and goes hosted.

### What CI needs, once

- **An Actions secret `RUNNER_PROBE_TOKEN`** — a fine-grained PAT on this repository with
  **Administration: Read** and nothing else. The workflow's own `GITHUB_TOKEN` cannot list
  runners at any permission setting, so without this the probe fails and every run goes
  hosted, which is the safe direction but not the intended one.
  [`scripts/runner-probe-token.sh`](../scripts/runner-probe-token.sh) walks the whole
  thing — it opens the right page, says which permission to set, and checks the token
  against the exact query the probe runs *before* storing it, because a token with the
  wrong permission does not fail loudly: it fails into the hosted fallback, which looks
  identical to a runner that happens to be off.
  ```sh
  ./scripts/runner-probe-token.sh
  ```
  It expires. When it does, runs quietly go hosted and stay there — the probe's log line
  (`this run goes to hosted`) is the only symptom, so it is worth a calendar note. Re-run
  that script to replace it.
- **Actions secrets** `TS_OAUTH_CLIENT_ID` and `TS_OAUTH_CLIENT_SECRET` — a Tailscale
  OAuth client scoped to `auth_keys` and tagged `tag:ci`. No SSH key: Tailscale SSH
  authenticates the runner as a tailnet node, so there is no key to hold in the first
  place.
- **A tailnet policy that lets a tagged node in.** `tag:ci` in `tagOwners`, and an SSH
  rule granting it the `deploy` user on the droplet. Without it the deploy job fails to
  reach the box; with `"action": "check"` instead of `"accept"` it would hang, because a
  runner cannot complete a browser re-authentication:
  ```json
  { "action": "accept", "src": ["autogroup:member"], "dst": ["tag:wpbl"], "users": ["root", "autogroup:nonroot"] },
  { "action": "accept", "src": ["tag:ci"],           "dst": ["tag:wpbl"], "users": ["deploy"] }
  ```
  A deploy from Homelab does not use the second rule and never joins as `tag:ci`: the box
  is already a tailnet node, so the job skips the join and reaches the droplet as *itself*,
  under the first rule. Both rules are load-bearing now, and #50's tightening has to keep
  both — lose the Homelab path and the only symptom is an `ssh` that hangs.
- **A checkout on the box that already contains `deploy.sh`.** CI runs the script *from*
  the box and the script is what fetches, so the very first deploy has nowhere to start
  from: `sudo -u deploy git -C /opt/wpbl-stats pull` once, and never again. A droplet
  rebuilt from scratch clones a checkout that has it.

### The box holds no registry credential

The repository is private, so its GHCR package is too — and yet nothing on the droplet
can log in to GHCR. That is deliberate. CI already opens an SSH connection to deploy;
it carries its own `GITHUB_TOKEN` over that connection, logs in for the length of the
pull, and logs out. The token is minted per workflow run, scoped by `permissions:
packages: read`, and is void by the time the job ends, so the box never stores anything
that reaches GitHub. The alternative — a classic PAT with `read:packages`, since
fine-grained tokens cannot authenticate to GHCR at all — would mean an account-wide,
non-expiring package-read credential living on an internet-facing machine.

`deploy.sh` does that login itself, from whatever the caller pipes into it, and logs out
from a trap so that a failed pull does not leave the token in `~deploy/.docker/config.json`
until it expires.

The cost is that **the droplet cannot fetch an image by itself**, and it is paid entirely
in incidents:

- **A rollback is one action only while the older image is still cached locally.** The
  deploy script keeps the running image plus the two newest others and sweeps the rest
  (the disk was otherwise filling at ~0.7 GiB/day), so that holds for the last two
  deploys. Older than that — or after a hand-run `docker image prune -a`, which takes
  every rollback target at once — rollback becomes log-in-then-pull, at the worst
  possible moment.
- **If GitHub Actions is broken, there is no automated path to production.** Deploying
  then means doing it by hand, from a machine that has credentials.

To supply that login by hand — once, to add the scope `gh` does not carry by default:

```sh
gh auth refresh -s read:packages
```

then, from your own machine, whenever the box genuinely needs to pull:

```sh
gh auth token | ssh deploy@wpbl-stats-1 'docker login ghcr.io -u Kombuchelada --password-stdin'
# ... pull, then:
ssh deploy@wpbl-stats-1 'docker logout ghcr.io'
```

Nothing persists on the droplet past that session. Your laptop is the break-glass path,
which is the same shape as everything else here: Tailscale SSH, the Terraform state, and
the env file all work that way.

### Deploys run as `deploy`, not root

CI authenticates as the `deploy` user (#42), which owns `/opt/wpbl-stats`, sits in the
`docker` group, and reads `/etc/wpbl/wpbl.env` through the `wpbl` group — the file stays
`0640 root:wpbl`. It cannot read `/etc/wpbl/tls`, so the origin private key is outside
the blast radius of a compromised deploy. The GitHub deploy key that clones the repo
lives in `/home/deploy/.ssh`, not root's.

Be clear-eyed about what that separation is worth: **membership of the `docker` group is
root-equivalent**, because anyone who can reach the daemon can mount the host filesystem
into a privileged container. `deploy` buys a distinct auditable identity, no direct root
login for CI, and no access to the origin key — not a boundary that contains a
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

Then, at an hour with no game on, from a machine with `gh` credentials:

```sh
gh auth token | ssh root@wpbl-stats-1 '/opt/wpbl-stats/deploy/capture.sh <commit-sha>'
```

As **root**, not the `deploy` user: `/etc/wpbl/capture.env` is 0600 and holds the
read-write Spaces key, which is exactly the credential CI's identity should not be able to
read. The script refuses to restart capture while the schedule says a game is in progress
(`FORCE=1` overrides, and says what it costs), materialises the stack file from the commit
without moving the shared checkout, pulls with the piped token, and brings it up.

Three things follow from this arrangement, and all three are the point:

- **"Deployed" and "on main" are different claims for capture, and only for capture.** Its
  image is built by every push and installed by a human, so it can lag main by days. Check
  what is actually running: `cat /var/lib/wpbl/capture-deploy/commit`.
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

**If something is wrong with the site itself**, roll back rather than debug forward — re-run
the last good deploy from the Actions UI. The database is not in the blast radius of a web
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

## Reboot

```sh
reboot
# then, once it answers again
docker compose --env-file /etc/wpbl/wpbl.env -f deploy/docker-compose.prod.yml ps
```

Every service is `restart: unless-stopped` with a healthcheck, so the stack should come
back without being asked. Docker's own service is enabled by the packaging; if the stack
does not return, that is the first thing to check.
