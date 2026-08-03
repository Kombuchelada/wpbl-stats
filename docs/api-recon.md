# API recon: official WPBL stats feed

Recon performed 2026-08-02, the league's second day. One game had finished
(`Final - Weather Delay`), one was in progress, 30 were unplayed. Everything below
was observed directly against the live service; re-verify before relying on it, since
a two-day-old feed is not a stable contract.

## Where the data is

`https://stats.womensprobaseballleague.com` serves a static shell at `/games/<id>`
whose `/games/app.js` bundle fetches same-origin JSON. There is **no authentication** —
no key, no cookie, no `Referer` check. Requests send `Accept: application/json`.

The site is a caching proxy in front of Presto Sports, not Presto itself. Every payload
carries `provider: "presto"` and a `presto_data` object holding the upstream response
verbatim, alongside normalized fields the proxy derives.

## Endpoints

| Endpoint | Result | Notes |
| --- | --- | --- |
| `GET /v1/games` | `{count, games[]}` — 32 games | Full season schedule; same per-game shape as the single-game endpoint, plus a `state` summary |
| `GET /v1/games/<id>` | game metadata, ~2.7 KB | IDs, names, `game_type`, `counts_in_standings`, `scheduled_start`, `completed_at`, `status`, `presto_data` |
| `GET /v1/games/<id>/boxscore` | full boxscore, ~82 KB | The substantive payload — see below |
| `GET /v1/teams` | `{count, teams[]}` — 4 teams | Mostly empty (see caveats) |
| `GET /v1/teams/<id>` | single team | Richer than the collection entry — has `logo_url`, `rpi_id`, `rpi_value` |
| `GET /v1/players` | 307 → `/v1/players/` → **404** | No player collection endpoint exists |

Season id for 2026 is `c9sgab9f9yx00z75` ("Womens Pro Baseball League 2026",
`startDate` 2026-03-01, `endDate` 2026-11-15). Presto classifies the league under
organization "Other (unaffiliated) pro baseball leagues" (`OPB`), sport `bsb`.

## Boxscore payload

Wrapped as `{boxscore: {...}}` with `game_id`, `provider`, `game_status`,
`source_updated_at`, and `fetched_at`. **The two timestamps differ** — `source_updated_at`
is Presto's, `fetched_at` is the proxy's. Both matter for reconciliation.

- **`status`** — live state: `complete`, `inning`, `half`, `batting_team_id`, `outs`,
  `balls`, `strikes`, `batter_name`, `pitcher_name`, base occupancy, `away_runs`, `home_runs`
- **`teams[]`** (2, tagged `side: away|home`) — `id`, `code` (e.g. `WPBL002`), `name`,
  `record`, `line[]` (runs per inning), `totals`, `players[]`, `starters[]`
- **`totals`** — `runs`, `hits`, `errors`, `left_on_base`, plus three stat groups:
  - `batting`: `ab bb cs double triple hr rbi sb sh sf so kl gdp hbp ibb hitdp hittp fly ground picked r h`
  - `pitching`: `ip bf pitches strikes er r h bb so kl hr double triple bk wp hbp ibb sfa sha fly ground gdp picked`
  - `fielding`: `po a e pb sba ci indp`
- **`players[]`** — `id`, `name`, `short_name`, `uniform`, `position`, `spot` (lineup slot),
  `bats`, `throws`, and `hitting` / `pitching` / `fielding` sub-objects. Rate stats
  (`obp`, `slg`, `ops`) arrive **precomputed as strings**; all counting stats are strings too.
- **`plays[]`** — 108 for the sample game. Each: `inning`, `half`, `team_id`, `sequence`,
  `batter_name`, `pitcher_name`, `outs`, base state, `narrative`, `event_type`, `is_hit`,
  `is_scoring_play`, `runs_scored`, `pitch_sequence` (e.g. `"FP"`), `pitch_events[]`,
  `fouls`, `balls`, `strikes`
- **`pitch_events[]`** — per pitch: `{sequence, code, type, description}`, e.g.
  `{1, "F", "foul", "Foul"}`. Pitch *sequence and outcome*, not measurement.

Note `plays[]` carries `batter_name` / `pitcher_name` as strings, not ids — joining plays
to `players[].id` requires name matching, which will break on duplicate or changed names.

## TrackMan

The game center renders a TrackMan panel, but it is **not in the boxscore payload**.
The bundle's placeholder reads *"TrackMan measurements will appear here when live
tracking is connected."* Whether it ever populates — and whether it carries velocity,
spin, and location or only event markers — is unresolved. It needs observing during a
live game, and the bundle's `event_type`/`kind` handling suggests a separate feed.

## Data quality caveats

The feed is in good shape overall — the game payload is comprehensive and every
plate-appearance outcome is correctly typed. The items below are edges to handle, not
evidence of a bad source.

1. **`event_type: "unknown"` mostly means "not a batting outcome."** 30 of 108 plays carry
   it, but ~22 are roster moves (`Jacqui Reynolds to p for Rakyung Kim.`,
   `Elodie Ciamarro pinch hit for Keira Izumi.`, `Katherine Murphy to lf.`) and ~5 are
   secondary baserunning annotations (advance on an error/throw/balk, `Failed pickoff
   attempt`). Two consequences: **the plays stream mixes substitutions with outcomes**, so
   play count ≠ plate appearances and any PA-derived stat must filter first; and the
   substitution entries are a gift — they let us reconstruct lineup order, appearance
   sequence, and pitcher-of-record without a separate feed.
   Three entries are genuinely malformed: one empty `narrative`, and two of the form
   `/  for Ayami Sato.` with the incoming player's name missing. Fail loudly on those
   rather than silently dropping a substitution.
2. **Ghost schedule entries.** `mcns90grkf4vinwa` is LA @ NY at `2026-08-01T22:00:00Z`,
   permanently `Not Started`, while the game that actually happened is
   `8alsgvzc90ypwphl` at `21:00:00Z` (`Final - Weather Delay`). Both appear in `/v1/games`
   with distinct ids. Requesting the ghost's boxscore returns a valid 796-byte empty
   shell, **not** a 404 — so an empty boxscore does not mean "not yet started."
3. **Blank records.** `gnja1cz7onrn3lmt` has empty `home_team_name` and `away_team_name`
   and collides on start time with a real game. Don't assume team fields are populated.
4. **`/v1/teams` standings are dead.** `wins`, `losses`, `ties` are all `0` and `record`,
   `streak`, `conference_record`, `color`, `division` are empty strings — even after a
   completed game. Live records appear in `boxscore.teams[].record` instead. Derive
   standings ourselves; don't trust that collection.
5. **`venue` is empty** on game metadata, despite the whole inaugural season being played
   at Robin Roberts Stadium.
6. **Everything numeric is a string.** Parse defensively.

## Implications for ingestion

- Archive at the **proxy** layer, and store `presto_data` intact — it is the raw upstream
  passthrough, and a normalizer is exactly where data quietly changes shape between
  seasons. Keep `source_updated_at` and `fetched_at` separately; they are not the same clock.
- Poll `/v1/games` for the schedule and `state` deltas, then pull boxscores for games whose
  `updated_at` moved. `state` gives `home_score`, `away_score`, `inning`, `half`, `outs`,
  `batter_id` without paying 82 KB per poll.
- Dedupe on `game_id`, but detect ghosts by matchup + start-time proximity, and treat
  `Not Started` with a nonempty sibling as suspect.
- No player collection endpoint exists, so the player universe has to be accumulated from
  boxscore `players[]` across games.

## Open questions

- Does TrackMan populate during a live game, and with what fields?
- Is there a websocket or SSE feed for live updates, or is the game center polling?
  (The bundle uses `fetch` with `cache: "no-store"` — polling is the likely answer.)
- Can the Presto origin be reached directly, behind the proxy?
- Do `game_type` values other than `regular` appear (postseason, exhibition)?
