# wpbl-stats

A stats reference site for the Women's Pro Baseball League (WPBL) — sortable leaderboards, player pages with game logs, box scores, and standings, built from play-by-play data archived since the league's inaugural game on August 1, 2026.

Think Baseball-Reference / FanGraphs, for the WPBL. Single-game box scores exist on the league's official stats site; what doesn't exist anywhere is the reference layer — sortable multi-player leaderboards, aggregated season stat lines, splits, and player pages that hold up across seasons. The fan sites currently filling that gap in search results are ad-farms. This aims to be the one you'd send to someone else.

## Status

Walking skeleton. `tools/capture.py` is still the recorder on duty, archiving the league feed continuously; its .NET replacement now exists as its own container and is being validated side by side before the Python worker retires (#45). The .NET web app ingests archived snapshots in-process and serves the site from them. See [docs/PLAN.md](docs/PLAN.md) for the full project plan: data-source recon, architecture, data model, and build phases.

## Running it

```sh
docker compose up --build
```

brings up Postgres and the site at <http://localhost:8090>. The site ingests the Archive itself — a background job inside the web process reads every archived snapshot under `archive/` ([ADR-0003](docs/adr/0003-capture-ingest-boundary-and-a-canonical-bucket.md)), so there is no separate ingest container to run.

Capture is not in that `up`. It sits behind a compose profile so a routine deploy cannot restart the one process that cannot lose a minute ([ADR-0003](docs/adr/0003-capture-ingest-boundary-and-a-canonical-bucket.md)); starting it is always a deliberate act, at an hour with no game on:

```sh
docker compose --profile capture up -d capture
```

It records into `archive/` and syncs from there to the Archive bucket. Point it at the bucket with a root-owned `capture.env` (`Archive__Store=s3` plus the read-write Spaces key, and `Capture__HeartbeatUrl` for the dead-man's switch); with no such file it syncs into `archive-bucket/` locally, which is the same shape with nothing at stake. Aim it somewhere other than the real feed with `Capture__BaseUrl` / `Capture__WebSocketUrl` — **two captures against one feed both write every frame**, so never run it while `capture.py` is recording the same games.

`archive/` is not in git — it's a local working copy of the Archive, whose canonical home is the Spaces bucket ([ADR-0003](docs/adr/0003-capture-ingest-boundary-and-a-canonical-bucket.md); the migration into it is still ahead, tracked under epic #34). On a machine without it, the stack comes up with an empty schedule until an archive is synced into place.

Tests spin up real Postgres via Testcontainers and ingest real archived payloads, so they need Docker running:

```sh
dotnet test
```

## Stack

- ASP.NET Core (.NET 10) + Blazor Web App — static SSR for reference pages, interactive Server rendering for live game pages
- PostgreSQL + EF Core
- Capture (Presto Sports JSON API + live websocket) alone in its own container, Ingest inside the web process — split on what's replaceable, [ADR-0003](docs/adr/0003-capture-ingest-boundary-and-a-canonical-bucket.md)
- Docker Compose on a DigitalOcean Droplet behind Cloudflare; DO Spaces holds the canonical Archive and the nightly backups — [ADR-0002](docs/adr/0002-one-droplet-under-compose-behind-cloudflare.md)

## Infrastructure

Everything the project owns at DigitalOcean and Cloudflare is declared in [`terraform/`](terraform/) — droplet, firewall, the canonical Archive bucket and its two scoped keys, a dedicated DO Project, the `wpblstats.com` zone, and the origin TLS certificate the droplet serves. What runs *on* the droplet is [`deploy/`](deploy/README.md). It has its own Terraform Cloud workspace (`your-tfc-org/wpbl-stats`) with **Local** execution: plans and applies run on your machine against local `TF_VAR_*` env vars, and only state goes to TFC. If a plan opens with "Initializing plugins and modules…", the workspace flipped to Remote execution — fix that in the TFC UI, not in the code.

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
- **Two scoped Spaces keys, not one.** Capture gets `readwrite` on the bucket, ingest gets `read`, and neither can see any other bucket in the account. `scripts/tf-sync.sh` writes both into `.env`; copying them onto the droplet's root-owned env file is a deliberate human step.
- **Editing `terraform/cloud-init.yaml.tftpl` does nothing to a running droplet.** `user_data` is read once at first boot and DigitalOcean can only "change" it by recreating the box — which would drop capture's live websocket — so `droplet.tf` ignores changes to it. Apply bootstrap edits over the tailnet by hand.
- **`cloud-init.yaml.tftpl` must stay pure ASCII, including comments.** DigitalOcean's metadata transport mangles multi-byte UTF-8, and cloud-init responds by discarding the *entire* config and booting an unconfigured box — no error anywhere the API can see. One em dash in a comment cost four rebuilds. A `precondition` on the droplet now fails the plan rather than letting it recur.
- **There is no inbound `22` rule.** Admin access is Tailscale SSH; the DO web console is the break-glass path, which is what the `ssh_key_name` key is for. If a future bootstrap failure ever leaves a droplet that never joins the tailnet, note that the box is then genuinely unreachable — recover it by fixing the template and replacing the droplet, or add a temporary firewall rule for a single source address and remove it immediately afterwards.
- **The Cloudflare zone is inert until cutover.** It holds proxied apex and `www` records, but the registrar still points elsewhere. `terraform output cloudflare_nameservers` is the switch.
- **The Cloudflare credential is not yet enough for `terraform/tls.tf`.** Issuing the Origin CA certificate and setting the zone to Full (strict) both fail with the current token: `403` on the zone settings (it lacks **Zone Settings: Edit**), and on the certificate a hostname-validation `1010` — "this zone is either not part of your account, or you do not have access to it" — which for a zone that demonstrably *is* on the account reads as an authorization failure in a validation error's clothes. Try adding **SSL and Certificates: Edit** and **Zone Settings: Edit** first; if the certificate still refuses, the other candidate is the credential *type*, since the Origin CA API historically wants an Origin CA Key (the provider's `api_user_service_key`, which conflicts with `api_token` and so would need a second provider alias). Untested either way — nothing in this repo can grant the permission.
- **The origin key is in Terraform state.** The Origin CA certificate's private key is generated by Terraform, so it lives in the TFC state alongside the Spaces secrets — the same trust boundary. It reaches the droplet by hand ([`deploy/README.md`](deploy/README.md)), and re-issuing it is one `apply`.

## Guiding rules

- **Capture-first:** every raw API response and websocket frame is archived before any parsing. The inaugural season only happens once.
- **Play-by-play is ground truth:** derived stat lines are reconciled against official boxscore totals; discrepancies fail loudly.
- **Season-scoped from day 1:** the league will grow; the schema assumes it.
- **Reference depth over recency:** the value is in the aggregate view — leaderboards, splits, career lines — not in being first to post a final score.
- **Clean by construction:** no ads, no third-party trackers, no notification prompts, no interstitials. The bar is a page you'd send to a friend without warning them first.

---

*Unofficial fan project — not affiliated with or endorsed by the Women's Pro Baseball League.*
