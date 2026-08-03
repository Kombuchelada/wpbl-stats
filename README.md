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

## Guiding rules

- **Capture-first:** every raw API response and websocket frame is archived before any parsing. The inaugural season only happens once.
- **Play-by-play is ground truth:** derived stat lines are reconciled against official boxscore totals; discrepancies fail loudly.
- **Season-scoped from day 1:** the league will grow; the schema assumes it.
- **Reference depth over recency:** the value is in the aggregate view — leaderboards, splits, career lines — not in being first to post a final score.
- **Clean by construction:** no ads, no third-party trackers, no notification prompts, no interstitials. The bar is a page you'd send to a friend without warning them first.

---

*Unofficial fan project — not affiliated with or endorsed by the Women's Pro Baseball League.*
