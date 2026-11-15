# WPBL Stats Site — "Baseball-Reference for the WPBL"

## Context

The Women's Pro Baseball League (WPBL) played its first game on **August 1, 2026** — yesterday. 4 teams (Boston Hunters, New York Heights, Los Angeles Queens, San Francisco Firebells), 30-game season through Sep 6, all games at Robin Roberts Stadium (Springfield, IL), all games on ESPN.

**Nobody has built a stats reference site.** Recon confirmed:
- Official site (`stats.womensprobaseballleague.com`): standings, schedule, rosters, per-game pages only. No leaderboards, no player pages, no season stat lines, no advanced metrics.
- `wpblscores.com`: fan-run scores/schedule tracker, no player stats.
- The player "explorer" on the official site is biographical only (height, hometown, position).

The goal: be first with a real reference site — sortable leaderboards, player pages with game logs, box scores, standings — and own the complete historical record of the inaugural season by archiving raw data from game 1.

**Update 2026-08-12 — that premise no longer holds.** `sportydolphin.fun/wpbl` is a real
competitor and is ahead of us on several fronts. It is a React SPA over Supabase, covering
MLB and WPBL, and as of its v1.33.0 it **defaults to WPBL over MLB**. It ships fast: v1.37.1
was dated 2026-08-10 with several releases that same day. What it already has that we
claimed as our differentiator:

- Batting and pitching **leaders**, player pages, team stats, standings with run
  differential, schedule, box scores (substitutions indented under the starter they
  replaced).
- **Per-pitcher pitch-location maps** built on the TrackMan activities — we hold the same
  766 activities and render nothing from them.
- WPBL-specific rule modelling, not just feed passthrough: they moved ERA to a **7-inning**
  basis on 2026-08-10.
- A public **API docs** route (`/wpbl/api`), courting the same data-consumer audience.
- PWA install, push notifications, a predictions game, a fan Discord.

Their whole store is readable anonymously (the Supabase publishable key ships in their JS
bundle), so their coverage is checkable at any time — that is how the TrackMan two-game
cliff was confirmed from outside our pipeline (see `docs/api-recon.md` § TrackMan).

What still differentiates us is narrower than "nobody else is doing it": the **raw
capture-first archive** (nobody else keeps the bytes), and depth of the reference layer —
splits, cross-season player pages, advanced metrics — rather than its existence.

## Data source (recon findings — the critical asset)

The official stats site runs on **Presto Sports** and exposes an **open, unauthenticated JSON API**:

| Endpoint | Contents |
|---|---|
| `GET /v1/games` | All 32 games: ids, teams, status, schedule, scores, `season_id`, timezone, `updated_at` |
| `GET /v1/games/{id}/boxscore` | Per-player hitting/pitching/fielding lines **plus full play-by-play**: ~108 plays/game with inning/half, batter, pitcher, base states, outs, event type, narrative text, `pitch_sequence`, and per-pitch `pitch_events` (ball/strike/foul codes) |
| `GET /v1/teams/{id}` | Team metadata + record |
| `WS /v1/ws?channels=game:{id},boxscore:{id}` | Live updates during games, **including TrackMan events** (pitch tracking). No REST endpoint for TrackMan was found — live capture may be the only way to get it |

Key facts learned from the API:
- Play-by-play is ground truth. Boxscore stat keys are **sparse/dynamic** (Presto omits zero-valued fields — sample hitting line had only `ab, h, r, rbi, obp, slg, ops, fly, ground`; no BB/SO/2B/3B/HR keys). Full stat lines must be **derived from PBP** and reconciled against boxscore totals.
- Games get corrected post-hoc (`source_updated_at`, "Final - Weather Delay") → ingestion must be idempotent and re-fetch recent games.
- `season_id` is everywhere → schema must be season-scoped from day 1 (league will grow).
- Responses carry `X-Data-Delay-Seconds` header; no robots.txt or ToS restrictions found.
- Data volume is tiny: 32 games × ~108 plays. Everything fits in memory; Postgres is for durability, not scale.

## Stack (user-chosen, with one adjustment)

**ASP.NET Core (.NET 10) + Blazor + PostgreSQL** — user proposed this; it's a good fit with one nuance:

- **Blazor Web App in static SSR mode** for all reference pages (leaderboards, player pages, box scores, standings). Server-rendered HTML, no per-visitor SignalR circuit → fast first paint, perfect SEO, scales with output caching. Leaderboard sorting via query params (`?sort=ops`) so sorted views are crawlable; optional JS/Blazor enhancement on top.
- **Interactive Server rendering (SignalR) only on live game pages** — a live gamecast is exactly what Blazor Server circuits are good at.
- **PostgreSQL** — to be explicit: the dataset is tiny (32 games/season), so the DB is chosen for durability, relational query power, and maintainability, *not* because scale forces a choice. Postgres scales far beyond anything this site will ever see; no exotic database is warranted.
- **EF Core + Npgsql** for the schema/migrations; hand-written SQL/Dapper where aggregation queries get hairy.
- **Two long-running jobs, split on replaceability** — Capture (records the feed into the Archive; unrepeatable) runs alone in its own container, and Ingest (derives the database from the Archive; repeatable) is a `BackgroundService` hosted inside the web process. The standalone ingest Worker deployable is retired. See [ADR-0003](adr/0003-capture-ingest-boundary-and-a-canonical-bucket.md).
- Deploy: **DigitalOcean Droplet** (user has a DO account) running **Docker Compose (Caddy + app + capture + Postgres)** behind **Cloudflare** (authoritative DNS, proxied, edge cache and DDoS layer; TLS is Full (strict) with Caddy terminating a Cloudflare Origin CA cert). **DO Spaces** holds the canonical Archive and nightly `pg_dump` backups. One box is plenty for a 4-team league; growth is a vertical resize, and App Platform was rejected. See [ADR-0002](adr/0002-one-droplet-under-compose-behind-cloudflare.md). (Railway was considered but capture's long-lived websockets + persistent archive volume fit a plain Droplet better and cheaper.)

## Architecture

```
Presto API ──poll──>  Capture  ──raw JSON──> droplet disk ──sync──> Spaces bucket
Presto WS  ──live──> (own container)          (working copy)     (canonical Archive,
                                                                  versioned, append-only)
                                                                        │
                                                                     nightly
                                                                      pull
                                                                        ▼
                                                                 Homelab (2nd copy)

Spaces bucket ──read──> Ingest (BackgroundService inside the web host)
                          ▼
                    Normalizer/PBP parser ──> Postgres (games, players, plays, pitches…)
                          ▼
                    Stats engine (recompute aggregates after each ingest)
                          ▼
              Blazor static SSR pages  +  SignalR live game page
```

**Capture-first rule:** every HTTP response body and every websocket frame is written to the archive *before* any parsing. Parser bugs must never lose data — the inaugural season only happens once.

## Repo layout

New repo at `~/wpbl-stats/`, served at `wpblstats.com`:

```
src/WpblStats.Web/        Blazor Web App (static SSR + live pages); hosts the ingest job
src/WpblStats.Ingest/     Ingest: the archive→database job Web hosts (library, not a deployable)
src/WpblStats.Capture/    (planned) Capture: poller, ws listener, byte-faithful writer
src/WpblStats.Core/       Domain model, archive store, PBP parser, stats engine
src/WpblStats.Data/       EF Core DbContext, migrations
tests/WpblStats.Tests/    Parser + stats unit tests (fixtures = real archived games)
tools/capture.py          Phase-0 standalone capture (retired 2026-08-14; kept as the feed's reference implementation)
terraform/                Droplet, firewall, Archive bucket + scoped keys, Cloudflare zone
docker-compose.yml, Caddyfile, scripts/ (check.sh, merge.sh, ship.sh: the local gate)
```

## Data model (core tables)

`seasons`, `teams`, `players` (bio + provider ids), `games` (status, schedule, linescore), `player_games` (per-game boxscore lines, hitting/pitching/fielding), `plays` (game, seq, inning/half, batter/pitcher ids, event_type, base state before/after, outs, runs, narrative), `pitches` (play id, seq, code, type), `raw_payloads` (url/channel, fetched_at, body jsonb, hash), `ws_frames`. Computed: `season_batting` / `season_pitching` aggregate tables refreshed after ingest.

Provider IDs (Presto's opaque ids like `fttth861nft1j2s7`) are the natural keys for upserts; keep them alongside our own ids.

## Phases

### Phase 0 — Archive NOW (first session, before anything else)
1. `tools/capture.py`: loop that snapshots `/v1/games`, every game's `/boxscore`, and team endpoints to timestamped JSON files; during scheduled game windows, also hold the websocket open and append frames to `.jsonl`. Polite: 60s+ poll interval, honest User-Agent, backoff on errors.
2. Backfill: fetch all 32 games' boxscores immediately (yesterday's games are already served).
3. Run it via cron/systemd on the local machine until Phase 4 moves it to the VPS.

### Phase 1 — Foundation
1. Scaffold .NET solution, Docker Compose (Postgres), EF Core schema + migrations.
2. Ingest: poll games index; fetch boxscores for games with `updated_at` newer than stored; archive raw; upsert normalized rows. Re-fetch anything updated in the last 7 days each cycle (post-hoc corrections).
3. **PBP parser** — the hard, valuable part. Parse `event_type` + narrative + pitch sequences into batting events (1B/2B/3B/HR/BB/HBP/SO/SF/SB/CS…). **Reconciliation test:** derived AB/H/R/RBI must match boxscore lines for every archived game; discrepancies fail loudly and quarantine the game for inspection.

### Phase 2 — Core reference site (v1 launch scope)
1. Stats engine: season + per-game aggregates, batting (AVG/OBP/SLG/OPS, counting stats) and pitching (ERA, WHIP, K/BB, IP…), qualified-player thresholds scaled to a 30-game season.
2. Pages (static SSR, output-cached, regenerated on ingest):
   - Home: standings, recent/today's games, league leaders strip
   - Leaderboards: sortable batting/pitching tables (query-param sort)
   - Player pages: bio, season line, full game log — one URL per player (the SEO asset)
   - Team pages: roster, schedule/results, team stats
   - Box scores: linescore, both teams' lines, full play-by-play
3. Sitemap.xml, canonical URLs, OpenGraph tags, "unofficial — not affiliated with WPBL" footer.

### Phase 3 — Near-live during games
1. Capture already subscribes to `/v1/ws` for in-progress games (schedule-aware) and archives every frame (this is also the only record of TrackMan events). What's missing is the *serving* half: applying those frames to a live game state inside the web host, alongside the ingest job.
2. Live game page: interactive Blazor Server component — linescore, current situation, live play feed, updating box.
3. Rebuild/invalidate cached static pages when a game goes final.

### Phase 4 — Deploy + first-mover polish
Specced in full as epic #34; the shape below is the summary, and the ADRs are the reasoning.

1. DO Droplet (`s-2vcpu-4gb`, `nyc3`) + Docker Compose + Caddy, behind Cloudflare on `wpblstats.com`. One public port, origin firewalled to Cloudflare ranges, admin over the tailnet only. All of it in `terraform/`.
2. GitHub Actions on push to main → GHCR → compose pull/up over the tailnet. Capture is excluded from automatic deploys and restarted deliberately, outside game hours. *(Superseded 2026-11-15, [ADR-0013](adr/0013-ci-is-local-and-github-only-records-the-verdict.md): nothing runs on GitHub; `scripts/check.sh` posts the gate's verdict, `scripts/ship.sh` builds on Homelab and loads the image onto the droplet over SSH, and there is no registry.)*
3. A new versioned Spaces bucket becomes the canonical Archive; capture syncs up to it, ingest reads from it, and Homelab pulls it down nightly as an independent second copy. Nightly `pg_dump` to the bucket with a 14-day lifecycle, plus one restore test before DNS cutover.
4. Monitoring: external uptime check on the public URL, dead-man's-switch on capture's write/sync cycle and both nightly crons, DO agent alerts on disk and CPU.
5. Google Search Console submission, lightweight analytics (Plausible/GoatCounter).
6. Port capture to .NET, prove it against `capture.py` with side-by-side archive diffs across real game days, then retire the Python worker. **Done 2026-08-14** — eight game days, the port a superset on every one, `capture.py`'s unit stopped and removed (#52, #54).

### Later (explicitly out of v1)
Advanced metrics (wOBA/FIP/WPA with league-derived constants once sample size allows), TrackMan visualizations, splits, CSV export/public API, 2027 multi-season support.

## Verification

- **Parser correctness:** reconciliation suite — for every archived game, PBP-derived totals == boxscore totals (team runs/hits, per-player AB/H/R/RBI); run by `scripts/check.sh` against the fixture games and, on Homelab, every archived game.
- **Spot-check truth:** compare 2–3 players' computed season lines against the official site and a hand-scored game.
- **End-to-end:** `docker compose up` → ingest real archive → browse leaderboards/player/box score pages locally; Lighthouse pass on player page (target: fast FCP, valid SEO metadata).
- **Live path:** during a real game window, confirm ws frames land in archive and live page updates without refresh.

## Risks & legal notes

- **API lock-down or format change** — biggest risk. Mitigations: capture-first archive from day 0, provider abstraction in ingest, polite low-volume access (facts/stats are not copyrightable — *Feist*, *NBA v. Motorola*; we scrape a public unauthenticated API and republish derived statistics).
- **Trademark:** don't use WPBL logos/wordmark in branding; clear unofficial disclaimer; site name should not be confusingly "official". **Decided 2026-08-03: the domain is `wpblstats.com`**, consciously overriding this caution's own example. The mitigations are the site principles that already exist — a prominent unofficial disclaimer, no league marks, no ad-farm behavior — and the fallback if the league ever objects is a rename, which costs redirects, not data.
- **Narratives:** play narrative text is functional description; store it, but lean on our own derived rendering for display.
- **League pivots** (new teams, playoff format, official advanced stats): season-scoped schema + we own history + we can out-ship a league vendor on UX.

## Open items for the user (not blocking build start)

1. ~~Site name + domain purchase via Namecheap (Phase 4).~~ Done — `wpblstats.com` purchased; see the trademark note above.
2. ~~Spin up the DO Droplet + Spaces bucket when we reach Phase 4 (existing DO account).~~ Declared in `terraform/`; provisioning tracked under epic #34.
