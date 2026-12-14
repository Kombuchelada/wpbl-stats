# wpbl-stats

A stats reference site for the Women's Pro Baseball League (WPBL) — sortable leaderboards, player pages with game logs, box scores, and standings, built from play-by-play data archived since the league's inaugural game on August 1, 2026.

Think Baseball-Reference / FanGraphs, for the WPBL. Single-game box scores exist on the league's official stats site; what doesn't exist anywhere is the reference layer — sortable multi-player leaderboards, aggregated season stat lines, splits, and player pages that hold up across seasons. The fan sites currently filling that gap in search results are ad-farms. This aims to be the one you'd send to someone else.

## Status

Walking skeleton. The .NET capture service is the sole recorder as of 2026-08-14: it ran side by side with `tools/capture.py` across eight live game days, recorded a superset every time, and the Python worker was retired on the strength of it (#52, #54 — the numbers are in [docs/capture-side-by-side.md](docs/capture-side-by-side.md)). `capture.py` remains in the tree as the only independent description of what the feed does, and as the other half of the replay harness; nothing runs it on a timer. The .NET web app ingests archived snapshots in-process and serves the site from them. See [docs/PLAN.md](docs/PLAN.md) for the full project plan: data-source recon, architecture, data model, and build phases.

## Running it

```sh
docker compose up --build
```

brings up Postgres and the site at <http://localhost:8090>. The site ingests the Archive itself — a background job inside the web process reads every archived snapshot under `archive/` ([ADR-0003](docs/adr/0003-capture-ingest-boundary-and-a-canonical-bucket.md)), so there is no separate ingest container to run.

To look at it from another device — a phone, a laptop — put it on the tailnet, which is one command rather than the hand-typed sequence it used to be (#90):

```sh
./scripts/dev-site.sh up      # build, seed, start, serve; prints the https URL
./scripts/dev-site.sh save    # dump the database as the seed for next time
./scripts/dev-site.sh down    # stop serving and stop the stack, keeping the data
```

The slow part of a cold start is not the build, it's the ingest: on a full `archive/` that is twenty thousand snapshots, and the site is not worth looking at until it finishes. So `save` writes a `dev-seed.dump` (gitignored, ~500 KB) and `up` restores it into an empty database before the web process starts — the ledger comes with it, so ingest skips everything the seed already covers and tops up only what's new. A stand-up from a destroyed volume is then half a minute rather than an hour.

`up` will not restore over a database that already holds a schema; there it leaves what's there and lets ingest top it up. To deliberately start clean, `docker compose down -v` first — the script never does that itself, because the volume is the thing that makes the next `up` quick.

The serve is on `:8443` rather than `:443`, since a machine's root serve is usually already something else's, and `down` turns off that one port rather than resetting the machine's whole serve config.

Capture is not in that `up`, and it is not in this file's stack at all. It runs on the
droplet, from `deploy/docker-compose.capture.yml`, which is the only stack that mounts an
Archive directory read-write — a routine deploy must not be able to start, stop or restart
the one process that cannot lose a minute ([ADR-0003](docs/adr/0003-capture-ingest-boundary-and-a-canonical-bucket.md)).

There was a `capture` profile in the root `docker-compose.yml` until 2026-08-31, mounting
`./archive` read-write. It was removed rather than fixed: on a dev machine `./archive` is
whatever that machine finds convenient — on Homelab it is now a symlink to the second copy
of the Archive at `$WPBL_DATA_ROOT/backups/wpbl-archive/archive` — and a writer one
`--profile capture` away from the backup is not worth keeping for a service nobody runs
locally.

Whether the .NET recorder writes what `capture.py` writes is checked, not argued about — one command runs both against a replay of real recorded traffic and diffs what each archived, and it proves the diff can fail before believing one that passes:

```sh
./scripts/capture-side-by-side.sh
```

That, the digest it compares, and how to run it on a live game day are [docs/capture-side-by-side.md](docs/capture-side-by-side.md).

The one deliberate exception was the side-by-side validation (#52), where both recorders ran against the real feed on purpose from 2026-08-05 to 2026-08-14. It was safe because they were on **different machines writing to different places** — `capture.py` on Homelab into its own `archive/`, syncing nowhere, and the .NET capture on the droplet into the bucket — and it was bounded because it cost a doubled load on the league's feed for the duration. It has since ended, `capture.py` is retired (#54), and Homelab's `archive/` is frozen where it stopped. Two captures on *one* machine still stomp each other in one `archive/`, and that has no exception.

`archive/` is not in git — it's a local working copy of the Archive, whose canonical home is the Spaces bucket ([ADR-0003](docs/adr/0003-capture-ingest-boundary-and-a-canonical-bucket.md)). On a machine without it, the stack comes up with an empty schedule until an archive is synced into place.

Tests spin up real Postgres via Testcontainers and ingest real archived payloads, so they need Docker running:

```sh
dotnet test
```

Before opening a PR, run [`scripts/check.sh`](scripts/check.sh) instead: the same suite, plus the archive gate where the mirror is, with the verdict posted on the commit (§ Deploying).

## Stack

- ASP.NET Core (.NET 10) + Blazor Web App — static SSR for reference pages, interactive Server rendering for live game pages
- PostgreSQL + EF Core
- Capture (Presto Sports JSON API + live websocket) alone in its own container, Ingest inside the web process — split on what's replaceable, [ADR-0003](docs/adr/0003-capture-ingest-boundary-and-a-canonical-bucket.md)
- Docker Compose on a DigitalOcean Droplet behind Cloudflare; DO Spaces holds the canonical Archive and the nightly backups — [ADR-0002](docs/adr/0002-one-droplet-under-compose-behind-cloudflare.md)

## Infrastructure

Everything the project owns at DigitalOcean and Cloudflare is declared in [`terraform/`](terraform/) — droplet, firewall, the canonical Archive bucket and its two scoped keys, a dedicated DO Project, the `wpblstats.com` zone, the Cache Rule that lets HTML be cached at the edge, and the origin TLS certificate the droplet serves. What runs *on* the droplet is [`deploy/`](deploy/README.md). It has its own Terraform Cloud workspace (`your-tfc-org/wpbl-stats`) with **Local** execution: plans and applies run on your machine against local `TF_VAR_*` env vars, and only state goes to TFC. If a plan opens with "Initializing plugins and modules…", the workspace flipped to Remote execution — fix that in the TFC UI, not in the code.

```sh
cp .env.example .env && chmod 600 .env   # then fill it in
set -a; source .env; set +a

terraform -chdir=terraform init
terraform -chdir=terraform plan
terraform -chdir=terraform apply

./scripts/tf-sync.sh                     # scoped Spaces keys → .env
```

Every var in `terraform/variables.tf` comes from `TF_VAR_<name>`; "No value for required variable" is almost always a missing export.

Why the topology looks like this — one droplet, one public port, Cloudflare in front — is [ADR-0002](docs/adr/0002-one-droplet-under-compose-behind-cloudflare.md). The bullets below are the operational consequences; the reasoning lives there.

Things worth knowing before you touch it:

- **The Archive bucket is `prevent_destroy` and versioned from birth.** Enabling versioning later would leave every already-written object unversioned forever, because an append-only archive never rewrites what it has.
- **A scoped Spaces key per consumer, not one for the box.** Capture gets `readwrite` on the bucket, ingest gets `read`, Homelab's nightly pull gets its own `read`, and none can see any other bucket in the account. `scripts/tf-sync.sh` writes all three into `.env`; copying the first two onto the droplet's root-owned env file is a deliberate human step, and the third belongs on Homelab and nowhere else.
- **Editing `terraform/cloud-init.yaml.tftpl` does nothing to a running droplet.** `user_data` is read once at first boot and DigitalOcean can only "change" it by recreating the box — which would drop capture's live websocket — so `droplet.tf` ignores changes to it. Apply bootstrap edits over the tailnet by hand.
- **`cloud-init.yaml.tftpl` must stay pure ASCII, including comments.** DigitalOcean's metadata transport mangles multi-byte UTF-8, and cloud-init responds by discarding the *entire* config and booting an unconfigured box — no error anywhere the API can see. One em dash in a comment cost four rebuilds. A `precondition` on the droplet now fails the plan rather than letting it recur.
- **There is no inbound `22` rule.** Admin access is Tailscale SSH; the DO web console is the break-glass path, which is what the `ssh_key_name` key is for. If a future bootstrap failure ever leaves a droplet that never joins the tailnet, note that the box is then genuinely unreachable — recover it by fixing the template and replacing the droplet, or add a temporary firewall rule for a single source address and remove it immediately afterwards.
- **The zone is live.** `wpblstats.com` went public on 2026-08-05 (#46): Namecheap points at `alberto`/`lauryn.ns.cloudflare.com`, the zone is `active`, and proxied apex and `www` records serve the droplet through Cloudflare at Full (strict). Cutting over a *new* zone repeats the order in `deploy/README.md`, and the order is forced.
- **Cloudflare rewrites the HTML the origin serves, and its defaults are on.** Email Address Obfuscation was replacing the about page's `mailto:` address with a `/cdn-cgi/l/email-protection` link and the literal text `[email protected]`, decoded back by an injected script — fine with JavaScript, a dead link and a placeholder without it, on the one page whose job is telling a reader how to report a wrong number (#71). It is now declared off in `terraform/scrape_shield.tf`. The lesson generalises: a test against the origin cannot see any of this, so what the edge serves is checked with `curl https://wpblstats.com/…`, not with the test suite.
- **The edge caches HTML only because one rule says so, and it caches it for exactly as long as the page asked.** The Free plan does not cache HTML however the origin asks, so `terraform/cache.tf` marks extensionless paths eligible and then defers to the response's own `Cache-Control` — which the site computes from domain state (`src/WpblStats.Web/Freshness/`, [ADR-0007](docs/adr/0007-pages-declare-their-own-freshness-and-nothing-purges.md)). Nothing purges on data change. Two things follow. An `override_origin` TTL added here would silently replace a computed answer with a typed one, and the tiers would stop widening by themselves when a season closes. And `/health` is named in the rule's expression as the one carve-out, because a response with no `Cache-Control` that is *eligible* falls back to Cloudflare's default TTL rather than to not caching. Verify it the way #71 taught — `curl -sI https://wpblstats.com/ | grep -i 'cf-cache-status\|cache-control'`, not the test suite; the first request after a deploy is a `MISS` and the second should be a `HIT`.
- **A zone Cloudflare has never activated cannot be issued an origin certificate, and that is not a permissions problem.** This one is issued and good until 2041, so it will not bite again here — but it cost two sessions and the diagnosis is worth keeping. The zone stays `pending` until it is authoritative, so `cloudflare_origin_ca_certificate.origin` is genuinely un-appliable until the nameservers move. It fails as `1010 "this zone is either not part of your account"`, which reads exactly like an authorization error and sent two sessions chasing token scopes and then the (now deprecated) Origin CA Key. The token needs **SSL and Certificates: Edit** and **Zone Settings: Edit** — that part was real, and fixing it made the three zone-settings resources apply on the first try. The certificate kept failing with the same credential that had just edited the zone, which is the tell. Before believing any permissions story here, check the zone's `status` — and if it is stuck at `pending`, [`deploy/README.md`](deploy/README.md) has the nudge that unsticks it.
- **The only lifecycle rule in the bucket is prefixed `backups/`, and that is load-bearing.** It expires nightly database dumps after 14 days. An unprefixed rule would delete the Archive — the one thing here that cannot be rebuilt — fourteen days at a time. Restoring a dump is [`deploy/RECOVERY.md`](deploy/RECOVERY.md); what watches what is [`deploy/MONITORING.md`](deploy/MONITORING.md).
- **DigitalOcean will not send alerts to an unverified address.** `TF_VAR_alert_email` has to be an email the DO account has verified, or the apply fails with `email is not verified` — which is why the disk and CPU alerts go to the account's own address rather than wherever you would prefer.
- **`cloudflare_origin_ca_certificate.hostnames` must be declared wildcard-first, and this is load-bearing.** It is a list, not a set, so the provider compares it positionally against what Cloudflare returns — and Cloudflare returns `*.wpblstats.com` before `wpblstats.com`. Declared the other way round, which is the way it reads naturally, every `plan` says `hostnames # forces replacement` and every `apply` revokes the live certificate and issues a new one. Nothing on the droplet is updated by that, so the site serves **526** from the moment of the apply until a human copies the new certificate across. It bit on the first plan after cutover, before any traffic existed. A clean `terraform plan` is `No changes`; a plan that mentions the certificate is this coming back.
- **The origin key is in Terraform state.** The Origin CA certificate's private key is generated by Terraform, so it lives in the TFC state alongside the Spaces secrets — the same trust boundary. It reaches the droplet by hand ([`deploy/README.md`](deploy/README.md)), and re-issuing it is one `apply`.

## Deploying

Nothing runs on GitHub ([ADR-0013](docs/adr/0013-ci-is-local-and-github-only-records-the-verdict.md)). Branch protection needs a paid plan this private repo does not have, so the gate is three local scripts and a hook, run on Homelab, where the Archive mirror and the cached test images are:

- **[`scripts/check.sh`](scripts/check.sh)** runs the full suite on a clean checkout's HEAD and then the archive gate — the reconciliation suite re-deriving every archived game rather than the committed fixtures — and posts the verdict to GitHub as a `local/check` commit status, e.g. `homelab · 990 tests · archive gate 259`. `--few-cores` runs the suite on two cores, the size of machine that finds the concurrency bugs a 32-core box hides.
- **[`scripts/merge.sh`](scripts/merge.sh) `<pr>...`** merges PRs onto `main` in order, running `check.sh` on each merge commit. A tracked `pre-push` hook ([`.githooks/pre-push`](.githooks/pre-push), turned on once per clone by [`scripts/setup-hooks.sh`](scripts/setup-hooks.sh)) refuses a push to `main` without a green `local/check`. `gh pr merge` and `git push --no-verify` bypass both, by design of what GitHub allows here, so don't.
- **[`scripts/ship.sh`](scripts/ship.sh) `[<sha>]`** is the only path to production. It refuses a commit that is not on `origin/main` or whose `local/check` is not green with the archive gate, then builds the web image from that commit, sends it to the droplet with `docker save | ssh docker load`, and runs `deploy/deploy.sh <sha>` there as the `deploy` user. No registry is involved and no registry credential exists anywhere ([`deploy/README.md`](deploy/README.md)).

A merge is not a deploy: production moves when someone runs `ship.sh`. Capture is never shipped with web: restarting it drops websocket frames that exist nowhere else ([ADR-0003](docs/adr/0003-capture-ingest-boundary-and-a-canonical-bucket.md)), so it goes out by hand at an hour with no game on — `./scripts/ship.sh --capture [<sha>]`, which runs `deploy/capture.sh` as root, in a compose project a web deploy cannot reach. A rollback is `./scripts/ship.sh <previous-commit-sha>`, or `deploy/deploy.sh <previous-commit-sha>` on the box while that image is still in its cache.

## The Archive's second copy

The bucket is the canonical Archive; Homelab holds a second copy of it, and the two are kept apart on purpose. Homelab **pulls** — nothing on the droplet pushes, and no credential that reaches Homelab exists there — so a compromise of the box cannot touch, corrupt or delete the copy ([ADR-0003](docs/adr/0003-capture-ingest-boundary-and-a-canonical-bucket.md)).

| Script | When | Direction |
| --- | --- | --- |
| [`scripts/archive-migrate.sh`](scripts/archive-migrate.sh) | Ran at the inversion and again at cutover; now only to rebuild a lost bucket | Homelab's working copy → bucket |
| [`scripts/archive-pull.sh`](scripts/archive-pull.sh) | Nightly at 04:30 from Homelab's crontab | bucket → `$WPBL_DATA_ROOT/backups/wpbl-archive/archive` |
| [`scripts/archive-dedup.sh`](scripts/archive-dedup.sh) | Once, by hand, after #57 — the backward half of capture's dedup | deletes byte-identical consecutive repeats under `rest/` |

Both verify with `rclone check --checksum` and refuse to report success with a difference outstanding; both use `copy` and never `sync`, so no deletion is ever replicated in either direction. The reasoning for each decision is in the script headers, which is where someone debugging one of them will be.

The pull reports to a dead-man's switch — set `ARCHIVE_PULL_HEALTHCHECK_URL` in `.env` to a healthchecks.io (or equivalent) ping URL. A missed night is the failure mode that matters, because a second copy that has silently stopped being fetched is worse than none: it is believed in. With the variable unset the pull still runs and says in its log that nothing is watching it — which is exactly how the quarantine watcher runs it on demand, deliberately, so that an extra pull at 9pm can never stand in for the nightly that did not happen.

Restoring the bucket from the second copy is the migration pointed at it — same script, same verification, and it only ever adds (it uses the read-write capture key, which is why it is a deliberate act and not a cron):

```sh
ARCHIVE_DIR=$WPBL_DATA_ROOT/backups/wpbl-archive/archive ./scripts/archive-migrate.sh
```

Prove that works before you need it. An untested recovery path is a hypothesis.

## Guiding rules

- **Capture-first:** every raw API response and websocket frame is archived before any parsing. The inaugural season only happens once.
- **Play-by-play is ground truth:** derived stat lines are reconciled against official boxscore totals; discrepancies fail loudly.
- **Season-scoped from day 1:** the league will grow; the schema assumes it.
- **Reference depth over recency:** the value is in the aggregate view — leaderboards, splits, career lines — not in being first to post a final score.
- **Clean by construction:** no ads, no third-party trackers, no notification prompts, no interstitials. The bar is a page you'd send to a friend without warning them first.

## Support

- **Questions and ideas:** ask in [Discussions](https://github.com/Kombuchelada/kombuchelada.github.io/discussions), one forum for all my projects.
- **Bugs:** [open an issue](https://github.com/Kombuchelada/wpbl-stats/issues/new/choose).
- **No GitHub account:** the [about page](https://wpblstats.com/about) says how to reach me, including how to report a wrong number.

If WPBL Stats is useful to you, you can [support my work on Ko-fi](https://ko-fi.com/captain_dan).

---

*Unofficial fan project — not affiliated with or endorsed by the Women's Pro Baseball League.*
