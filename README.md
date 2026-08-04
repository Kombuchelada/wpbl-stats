# wpbl-stats

A stats reference site for the Women's Pro Baseball League (WPBL) — sortable leaderboards, player pages with game logs, box scores, and standings, built from play-by-play data archived since the league's inaugural game on August 1, 2026.

Think Baseball-Reference / FanGraphs, for the WPBL. Single-game box scores exist on the league's official stats site; what doesn't exist anywhere is the reference layer — sortable multi-player leaderboards, aggregated season stat lines, splits, and player pages that hold up across seasons. The fan sites currently filling that gap in search results are ad-farms. This aims to be the one you'd send to someone else.

## Status

Walking skeleton. The raw-capture worker (`tools/capture.py`) archives the league feed continuously; the .NET stack ingests archived games-index snapshots and serves a schedule page. See [docs/PLAN.md](docs/PLAN.md) for the full project plan: data-source recon, architecture, data model, and build phases.

## Running it

```sh
docker compose up --build
```

brings up Postgres, the ingest worker (which ingests every archived games-index snapshot under `archive/`), and the site at <http://localhost:8090>.

`archive/` is not in git (it's the capture worker's output, backed up to DO Spaces) — on a machine without it, the stack comes up with an empty schedule until an archive is synced into place.

Tests spin up real Postgres via Testcontainers and ingest real archived payloads, so they need Docker running:

```sh
dotnet test
```

## Stack

- ASP.NET Core (.NET 10) + Blazor Web App — static SSR for reference pages, interactive Server rendering for live game pages
- PostgreSQL + EF Core
- .NET Worker for ingestion (Presto Sports JSON API + live websocket)
- Docker Compose on a DigitalOcean Droplet; DO Spaces for archive + backups

## Infrastructure

Everything the project owns at DigitalOcean and Cloudflare is declared in [`terraform/`](terraform/) — droplet, firewall, the canonical Archive bucket and its two scoped keys, a dedicated DO Project, and the `wpblstats.com` zone. It has its own Terraform Cloud workspace (`your-tfc-org/wpbl-stats`) with **Local** execution: plans and applies run on your machine against local `TF_VAR_*` env vars, and only state goes to TFC. If a plan opens with "Initializing plugins and modules…", the workspace flipped to Remote execution — fix that in the TFC UI, not in the code.

```sh
cp .env.example .env && chmod 600 .env   # then fill it in
set -a; source .env; set +a

terraform -chdir=terraform init
terraform -chdir=terraform plan
terraform -chdir=terraform apply

./scripts/tf-sync.sh                     # scoped Spaces keys → .env
```

Every var in `terraform/variables.tf` comes from `TF_VAR_<name>`; "No value for required variable" is almost always a missing export.

Things worth knowing before you touch it:

- **The Archive bucket is `prevent_destroy` and versioned from birth.** Enabling versioning later would leave every already-written object unversioned forever, because an append-only archive never rewrites what it has.
- **Two scoped Spaces keys, not one.** Capture gets `readwrite` on the bucket, ingest gets `read`, and neither can see any other bucket in the account. `scripts/tf-sync.sh` writes both into `.env`; copying them onto the droplet's root-owned env file is a deliberate human step.
- **Editing `terraform/cloud-init.yaml.tftpl` does nothing to a running droplet.** `user_data` is read once at first boot and DigitalOcean can only "change" it by recreating the box — which would drop capture's live websocket — so `droplet.tf` ignores changes to it. Apply bootstrap edits over the tailnet by hand.
- **`cloud-init.yaml.tftpl` must stay pure ASCII, including comments.** DigitalOcean's metadata transport mangles multi-byte UTF-8, and cloud-init responds by discarding the *entire* config and booting an unconfigured box — no error anywhere the API can see. One em dash in a comment cost four rebuilds. A `precondition` on the droplet now fails the plan rather than letting it recur.
- **There is no inbound `22` rule in normal operation.** Admin access is Tailscale SSH. The one exception is `debug_ssh_source`, below.
- **`debug_ssh_source` is a break-glass hatch and must be left empty.** Setting it to a CIDR adds an inbound `22` rule for that source on the next apply; a `/0` is rejected outright. It exists because a droplet whose only entrance is its own boot script is undiagnosable when that script fails — which is how the ASCII bug above was finally caught. Note it exposes **key-based root**, not a scoped deploy user. Close it with `unset TF_VAR_debug_ssh_source` and re-apply; the rule is always visible in a plan, so confirm it's gone.
- **The Cloudflare zone is inert until cutover.** It holds proxied apex and `www` records, but the registrar still points elsewhere. `terraform output cloudflare_nameservers` is the switch.

## Guiding rules

- **Capture-first:** every raw API response and websocket frame is archived before any parsing. The inaugural season only happens once.
- **Play-by-play is ground truth:** derived stat lines are reconciled against official boxscore totals; discrepancies fail loudly.
- **Season-scoped from day 1:** the league will grow; the schema assumes it.
- **Reference depth over recency:** the value is in the aggregate view — leaderboards, splits, career lines — not in being first to post a final score.
- **Clean by construction:** no ads, no third-party trackers, no notification prompts, no interstitials. The bar is a page you'd send to a friend without warning them first.

---

*Unofficial fan project — not affiliated with or endorsed by the Women's Pro Baseball League.*
