# API recon: official WPBL stats feed

Recon performed 2026-08-02, the league's second day. One game had finished
(`Final - Weather Delay`), one was in progress, 30 were unplayed. Everything below
was observed directly against the live service; re-verify before relying on it, since
a two-day-old feed is not a stable contract.

## Where the data is

`https://stats.womensprobaseballleague.com` serves a static shell at `/games/<id>`
whose `/games/app.js` bundle fetches same-origin JSON. Public endpoints need **no
authentication** — no key, no cookie, no `Referer` check. Requests send
`Accept: application/json`. (Two doors have shut since: the spec endpoints below, and
one `/v1/…` route noted in the table.)

**The service publishes its own OpenAPI contract** (found 2026-08-09, after the original
recon reverse-engineered the API from `app.js`): Swagger UI at `/docs`, spec at
[`/openapi.yaml`](https://stats.womensprobaseballleague.com/openapi.yaml). It calls
itself the *WPBL Stats Collector API* and tags every operation `Public`, `Partner`,
`Admin`, `WebSocket`, or `Webhook`. `app.js` only calls a fraction of what exists, and
the endpoints it never touches are the interesting ones (§ Endpoints).

**Both spec endpoints are shut as of 2026-09-05.** `/openapi.yaml` and `/docs` now answer
`401 authentication required` with `WWW-Authenticate: Basic realm="WPBL Stats"` — HTTP
Basic at the proxy in front of the service, not the `X-API-Key` scheme the spec itself
describes, so a partner key would not open it either. This section used to say "read the
spec before reverse-engineering anything here" and that instruction is no longer
followable: the endpoint table below, with its operation tags, is now the only record of
what the spec said while it was open, it cannot be re-read, and nothing will say whether
it has changed since 2026-08-09. Everything the site runs on is unaffected — every
`Public` `/v1/…` route tried that day answered 200 unauthenticated exactly as before,
with the one exception in the table.

Public responses are *delayed*, and the delay is advertised in an `X-Data-Delay-Seconds`
response header. Measured value: **5 seconds**. `Partner` endpoints take an `X-API-Key`
header and serve the undelayed view; several `Public` endpoints accept the same key
optionally to skip the delay. Five seconds is not worth a credential for a reference
site — we are a leaderboard, not a live-odds desk — so **we run entirely on the public
tier by choice**, not by exclusion.

The site is a caching proxy in front of Presto Sports, not Presto itself. Every payload
carries `provider: "presto"` and a `presto_data` object holding the upstream response
verbatim, alongside normalized fields the proxy derives.

## Endpoints

Everything below is `Public` (no key) unless marked 🔑. The rows marked **(new)** were
found in `/openapi.yaml` on 2026-08-09 and are not called by `app.js`.

| Endpoint | Result | Notes |
| --- | --- | --- |
| `GET /v1/games` | `{count, games[]}` — **paginated: 50 entries unless asked otherwise** (58 in the season on 2026-09-03) | Full season schedule; same per-game shape as the single-game endpoint, plus a `state` summary. `limit`/`offset` both work and `count` is the page's, not the season's — **caveat 48**, which cost a fortnight of truncated schedule |
| `GET /v1/games/<id>` | game metadata, ~2.7 KB | IDs, names, `game_type`, `counts_in_standings`, `scheduled_start`, `completed_at`, `status`, `presto_data` |
| `GET /v1/games/<id>/boxscore` | full boxscore, ~82 KB | The substantive payload — see below. Its `tracking_activity` is capped at 200; **the cap is the embed, not the data** — see § TrackMan |
| `GET /v1/games/<id>/activity` | **(new)** complete tracking, paginated — **🔑 as of 2026-09-05** | `limit`/`offset`, `limit=1000` accepted. **The uncapped TrackMan feed** — the single most important endpoint we were not calling. See § TrackMan. It answered `401 missing api key` for every game tried on 2026-09-05, having served a 200 as recently as the capture of 2026-08-30; alone among the `Public` `/v1/…` routes, it now needs the key |
| `GET /v1/games/<id>/state` | **(new)** live state only | Cheap poll for score/inning/count without the 82 KB boxscore |
| `GET /v1/games/<id>/changes` | **(new)** 🔑 | Ordered change events with `afterSequence` **replay** — the partner answer to a dropped socket |
| `GET /v1/games/<id>/pitches` | **(new)** 🔑 | Pitch events |
| `GET /v1/games/<id>/hits` | **(new)** 🔑 | Batted-ball events |
| `GET /v1/teams` | `{count, teams[]}` — 4 teams | Mostly empty (see caveats) |
| `GET /v1/teams/<id>` | single team | Richer than the collection entry — has `logo_url`, `rpi_id`, `rpi_value` |
| `GET /v1/teams/<id>/players` | **(new)** roster, ~16 KB | Supersedes the "no player endpoint" finding below |
| `GET /v1/teams/<id>/stats`, `/games` | **(new)** team season stats, game log | |
| `GET /v1/players/<id>` | **(new)** single player, ~1 KB | `/v1/players` *collection* is still 404; the by-id route exists and works |
| `GET /v1/players/<id>/stats`, `/games` | **(new)** 400 without params | Route exists; required query params not yet worked out |
| `GET /v1/seasons/<sid>/standings` | **(new)** official standings, ~2.4 KB | W/L, GB, run diff, home/away, last ten, streak — **and an explicit `tiebreak_policy`**, see caveats |
| `GET /v1/seasons/<sid>/leaders` | **(new)** season leaders | |
| `GET /v1/seasons/<sid>/stats` | **(new)** all player+team stats, ~59 KB | One call for the whole season |
| `GET /healthz` | **(new)** liveness | |
| `POST /webhooks/trackman/{session,activity}` | **(new)** inbound | Not ours to call — but they document that **TrackMan Stadium pushes to this service directly**, see § TrackMan |
| `/internal/...` | **(new)** 🔑 admin | Partner-key issuance, TrackMan sync/discover, reconciliation, data-quality reports. Documented, not for us |
| `GET /v1/players` | 307 → `/v1/players/` → **404** | No player *collection* endpoint; bios and portraits still come from the league's WordPress site, see below |

Season id for 2026 is `c9sgab9f9yx00z75` ("Womens Pro Baseball League 2026",
`startDate` 2026-03-01, `endDate` 2026-11-15). Presto classifies the league under
organization "Other (unaffiliated) pro baseball leagues" (`OPB`), sport `bsb`.

**`endDate` is not the end of the regular season and is not the end of play.** The last
regular-season game is 2026-09-06 and the Championship finishes on 2026-09-22; 2026-11-15
is the outer bound of the competition and nothing happens between. It is neither ingested
nor rendered, and ADR-0012 turns on not using it: the regular-season boundary comes from
the league's own game records instead (§ "The `game_type` taxonomy", issue #211).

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
  - `fielding`: `po a e pb sba ci indp` — **the totals set, which is not the player set**;
    a player's carries `csb` and never `ci`. See caveat 37.
- **`players[]`** — `id`, `name`, `short_name`, `uniform`, `position`, `spot` (lineup slot),
  `bats`, `throws`, and `hitting` / `pitching` / `fielding` sub-objects. Rate stats
  (`obp`, `slg`, `ops`) arrive **precomputed as strings**; all counting stats are strings too.
  The `fielding` sub-object is `po a e` always plus `indp sba csb pb` when non-zero, and
  three of those seven do not sum to the team total — caveats 37 and 38.
- **`plays[]`** — 108 for the sample game. Each: `inning`, `half`, `team_id`, `sequence`,
  `batter_name`, `pitcher_name`, `outs`, base state, `narrative`, `event_type`, `is_hit`,
  `is_scoring_play`, `runs_scored`, `pitch_sequence` (e.g. `"FP"`), `pitch_events[]`,
  `fouls`, `balls`, `strikes`
- **`pitch_events[]`** — per pitch: `{sequence, code, type, description}`, e.g.
  `{1, "F", "foul", "Foul"}`. Pitch *sequence and outcome*, not measurement.
- **`tracking_activity[]`** — TrackMan measurements, on the few games where tracking ran,
  arriving days after finality and capped at the newest 200 items. **This embed is not
  the whole list** — `GET /v1/games/<id>/activity` serves the complete game uncapped;
  see § TrackMan.

Note `plays[]` carries `batter_name` / `pitcher_name` as strings, not ids — joining plays
to `players[].id` requires name matching, which will break on duplicate or changed names.

## Live websocket

The game center opens a websocket once a game is active:

```
wss://stats.womensprobaseballleague.com/v1/ws?channels=game:<id>,boxscore:<id>
```

Same host, no auth, channels comma-joined and URL-encoded. Observed envelope types:

| `envelope.type` | Channel | Meaning |
| --- | --- | --- |
| `subscribed` | — | subscription ack |
| `game_snapshot` | game | full game-state push on connect |
| `boxscore_snapshot` | boxscore | full boxscore push on connect |
| `boxscore_updated` | boxscore | boxscore change (see below — not a patch) |
| `status_changed` | game | `entity_type: game_state`, scalar diff, e.g. `"In Progress - Top of 3rd"` → `"…Bottom of 3rd"` |
| `score_changed` | game | `entity_type: game_state`, scalar diff |
| `tracking_activity_updated` | boxscore | TrackMan item, in `data.new_value` — see § TrackMan; arrives in a reconciliation burst days after finality |

`status_changed` and `score_changed` were not visible in the JS bundle and only
turned up once a capture was left running against a live game. Assume the list above
is still incomplete: archive every frame regardless of `type`, which is what
`tools/capture.py` does.

The two `game`-channel events are **cheap scalar diffs** — `old_value` and `new_value`
are plain strings, a few hundred bytes. Only `boxscore_updated` carries the heavy
payload. If a future consumer needs live score and inning without the 77 KB, subscribing
to `game:<id>` alone is enough.

Every envelope carries:

```
type, channel, game_id, global_sequence, game_sequence, timestamp, data
```

and `data` carries:

```
change_type, entity_type, entity_id, path, old_value, new_value,
correlation_id, metadata
```

Two things matter here.

**`global_sequence` and `game_sequence` are monotonic counters.** Three consecutive
captured frames ran 433/434/435 and 137/138/139 with no gaps. That gives us real gap
detection — if a reconnect skips sequences, we know exactly what we missed and can
backfill from REST rather than guessing.

**Deltas are not patches.** `boxscore_updated` ships the *entire* boxscore in both
`old_value` and `new_value` — roughly 77 KB per update, several updates per minute during
play. Diffing is left to the consumer. Budget disk accordingly: a full game at this rate
is on the order of tens of MB of websocket traffic, mostly redundant. Capture it anyway;
compression handles the redundancy and the sequence numbers are only meaningful if the
stream is complete.

**This is the capture-first target** — the snapshot-plus-delta stream is the highest-fidelity
view of a game as it happens, and the one thing that cannot be backfilled.
`tools/capture.py` implements it.

## TrackMan

**It lit up, then it stopped.** (Recon 2026-08-07; the paragraphs below supersede the
original 2026-08-02 finding that tracking was off at the source.) TrackMan data is
Statcast-grade — per-pitch release speed, spin rate, extension, vertical/horizontal break,
and plate location; per-batted-ball exit speed, launch angle, horizontal angle, and
(sometimes) distance — but it exists for **exactly two games, both from the opening
series**: `8alsgvzc90ypwphl` (Aug 1, 382 activities) and `qk2oug9ikob2a1hl` (Aug 2, 384).
Nothing since.

**How it arrives: reconciliation, days after finality.** `8alsgvzc90ypwphl` (played
Aug 1) got its data on 2026-08-03T14:32Z as a burst of ~526 `tracking_activity_updated`
frames over four seconds, each tagged `event_type: "rest_reconciliation"`, followed by
`boxscore.tracking_activity` appearing in the REST payload two minutes later.
`qk2oug9ikob2a1hl`'s list appeared sometime between Aug 3 and Aug 6.

**The reconciliation-lag hedge was wrong; the source went dark.** This section used to
read "arrival lag is days and per-game, so 'no tracking' never means 'no tracking
coming'." Recheck 2026-08-12: all six games from Aug 5 onward (`v7zr9elz0xc5lqbw`,
`tcvtrxvuqrl488nu`, `qik38y6p8336rqzc`, `dmgjo870o24ty4q8`, `8m8qyyfytlcngh7s`,
`uqnlzivjhyjg4cj9`) return `count: 0` from `/v1/games/<id>/activity`, and an empty
`boxscore.tracking_activity`, while all six carry a full `plays[]` (89–111 each) — so the
games ingested fine and only tracking is absent. A two-day reconciliation lag does not
explain seven days across six consecutive games. Read this as TrackMan Stadium capture
having run for the opening series and not since: a source-side gap, not a retrieval one.

Confirmed from outside our own pipeline, which is what rules out "we queried it wrong":
`wpblscores.com` renders no pitch-level data for any game (not even the two tracked ones),
and `sportydolphin.fun` — which ingests the same feed into its own store — holds 766
tracking rows total, split 382/384 across those same two `api_game_id`s, with all eight
Finals otherwise ingested. Three independent consumers, same cliff. See `docs/PLAN.md`
§ Context for the competitive read on sportydolphin.

Two consequences. Tracking is **not** a dependable feed: anything built on it must degrade
to nothing, since six games in eight have none — see caveat 27. And "no tracking yet" is no
longer a reason to keep watching a final game, which retires the last argument for #68
(closed) and #69 (closed); nothing here reopens either.

One activity, shortened (`kind: "pitch"`; a `"hit"` adds `hit_type`, `exit_speed`,
`launch_angle_deg`, `horizontal_angle_deg`, sometimes `distance` — *alongside* the pitch
fields, because a hit activity carries the pitch that produced it):

```
{"activity_id": "<session uuid>:<play uuid>", "provider": "trackman",
 "session_id": "…", "play_id": "…", "event_type": "rest_reconciliation",
 "kind": "pitch", "sequence": 219, "occurred_at": "2026-08-02T01:05:49.43575Z",
 "inning": 4, "half": "top",
 "pitcher_id": "n4n9isveqnhvmxn1", "provider_pitcher_id": "1000589389",
 "pitcher_name": "Kim, Rakyung", "batter_id": "…", "batter_name": "…",
 "pitch_type": "Fastball", "release_speed": 70.7023, "speed_unit": "mph",
 "spin_rate_rpm": 1936.7773, "extension": 5.67178, "distance_unit": "feet",
 "vertical_break": -45.13758, "horizontal_break": -3.23532,
 "plate_location_height": 1.19814, "plate_location_side": 0.17601,
 "created_at": "…", "updated_at": "…"}
```

Reading notes, all verified against both games' lists:

- **`pitcher_id`/`batter_id` are Presto player ids** — the same key space as
  `players[].id`, so tracking joins the roster exactly. `provider_*_id` are TrackMan's
  own ids (a different number space; one pitcher appears as 8-digit where everyone else
  is 10-digit). Ids are sometimes absent; so are `inning`/`half`/names on about a
  quarter of activities — warm-up or between-play measurements, served placement-less.
- **Names are `"Last, First"`, with the league's spellings, not the feed's** — the same
  woman is `Foxx, Maggie` here and `Maggie Fox` in the boxscore (caveat 17 inverted:
  tracking agrees with the league's directory). It has its own corruption too:
  `Sato, Ayami Sato`. Join on the ids, never the names.
- **`play_id` is a TrackMan uuid, not Presto's play `sequence`** — there is no key
  joining an activity to `plays[]`; any matching must be derived from inning/half,
  `occurred_at` order, and the player ids.
- **`sequence` is not game order** (inning-4 activities carry sequences 5–526 in
  overlapping ranges); order by `occurred_at`.
- **`occurred_at` is the only *actual* game time the feed exposes anywhere** — first and
  last activity bracket the real first and last pitch, where game metadata only ever
  says `scheduled_start`.
- `pitch_type` vocabulary so far: `Fastball`, `FourSeamFastBall`, `Curveball`, `Slider`,
  `ChangeUp`, `Splitter`, `Undefined`, or absent. `hit_type`: `GroundBall`, `FlyBall`,
  `LineDrive`, `Popup`, `Undefined`. Open vocabularies; store verbatim. Note the feed
  spells one pitch two ways — `Fastball` 176/200 times against `FourSeamFastBall` once per
  game — so anything that groups by `pitch_type` is grouping by spelling.
- **The activities carrying a `pitcher_id` are exactly the game's official pitches**, which
  is the one check available on a feed nothing else can prove. In `qk2oug9ikob2a1hl` the 289
  id-bearing activities equal the 289 pitches the boxscore's pitching lines total, and five
  of seven pitchers match to the pitch; the other two are Eckert +2 and Dumais −2, an
  attribution swap between relievers that nets to zero. The ~95 remaining activities carry
  no `pitcher_id`, no `inning` and no name: they are the surplus over the official count —
  warm-up and between-play measurements — not pitches the join lost.
- **A pitcher can be missing her ids entirely.** In `8alsgvzc90ypwphl`, Maggie Fox's 38
  official pitches appear as 37 activities with `pitcher_name: "Foxx, Maggie"` and no
  `pitcher_id` on any of them, which is why that game's id-bearing total is 251 against 289
  official. Joining on ids costs her whole outing; joining on names means matching
  `"Foxx, Maggie"` to the boxscore's `"Maggie Fox"` (caveat 17), which is a guess. The rows
  are archived and ingested either way.
- `strike_zone_decision`, which the JS renderer declares, has not appeared.
- **There is no fielding in the tracking feed, and no way to join one to it.** Checked
  2026-08-16 against the full archived 384-activity list while adding fielding to the
  player pages (issue #127), because the ticket asked whether the two tracked games might
  carry richer fielding than their box scores. They do not: all 34 keys are pitch or
  batted-ball measurement plus pitcher and batter identity. No activity names a fielder,
  carries a position, or holds a key that would reach one — `play_id` is a TrackMan uuid
  that joins to nothing in `plays[]` (above). The nearest thing to defence here is
  `hit_type` with `distance`/`horizontal_angle_deg`, which locates roughly where a ball
  went and never who fielded it. **The official box score's `fielding` sub-object is the
  only fielding the provider publishes anywhere** — see caveats 37 and 38 for its shape.
  Worth recording as a negative result: the question is a natural one and answering it
  again costs a full pass over both games' lists.

**The 200 cap is a property of the boxscore embed, not of the data.**

> **Superseded 2026-08-09.** This section previously concluded that everything before
> the newest 200 activities was "served nowhere afterwards" and that qk2's innings 1–3
> were "gone, including from the provider". That was wrong, and it was wrong because the
> recon only ever looked at the endpoints `app.js` calls. **`GET /v1/games/<id>/activity`
> serves the complete game**, and always did.

`boxscore.tracking_activity` is capped at the newest 200 items, and that part still
holds — both tracked games embed exactly 200, starting mid-game. But the dedicated
activity endpoint is paginated (`limit`, `offset`; `limit=1000` is accepted and returns
everything) and complete:

| Game | in boxscore | via `/activity` | innings covered |
| --- | --- | --- | --- |
| `8alsgvzc90ypwphl` | 200 | **382** | 1–7 (complete) |
| `qk2oug9ikob2a1hl` | 200 | **384** | 1–7 (complete) |

Verified three ways on 2026-08-09:

- **The boxscore's 200 are a strict subset** of the endpoint's 382 — zero ids appear in
  the embed that the endpoint lacks.
- **Field-for-field identical.** Both serve the same 34 keys, so the endpoint is a
  drop-in for the embedded list — no new mapping.
- **The endpoint is a strict superset of our websocket capture.** All 108 distinct
  activity ids in `ws/8alsgvzc90ypwphl/*.jsonl` are present in the endpoint's 382, which
  adds 274 the socket never saw. There are no ws-only ids.

The practical consequence is large: **766 activities are retrievable for the two tracked
games where we could previously see 400**, and no data was ever lost. The live frame
burst is *not* the only complete copy, catching the burst is not load-bearing, and
`qk2oug9ikob2a1hl`'s innings 1–3 were recoverable with a single unauthenticated GET —
until 2026-09-05, when the endpoint started answering `401 missing api key` (§ Endpoints).
This substantially undercuts the rationale for #68 and #69 — reduced from "the only way
to ever obtain this data" to a latency and belt-and-braces argument. Revisit both.

**Capture therefore keeps listening past finality** (#68). A game reads as final long
before it is done speaking, so `Schedule.IntentFor` returns `Reconciliation` rather than
`None` for the `Capture:ReconciliationDays` (default 12) after a game completed: the
websocket stays subscribed for the burst — believed at the time to be the only uncapped
copy, which `/v1/games/<id>/activity` has since disproved — and both REST snapshots are
retaken hourly (`Capture:ReconciliationSnapshotSeconds`).

**The activity endpoint is captured, under `rest/activity/` (#85).** Alongside every
boxscore snapshot, `GameCapture` takes `/v1/games/<id>/activity?limit=1000&offset=…`,
pages on `offset` until a short page, and archives each page verbatim as
`rest/activity/<game id>/<stamp>-<offset>.json` — one stamp per pass, so a paged list
files together and sorts in served order. That makes the complete list ours rather than
the provider's to keep serving, and it demotes the socket and the boxscore embed to what
they now are: a faster copy and a partial one. The two failures are contained separately,
so a provider having a bad minute with one snapshot still files the other, and neither can
take the socket down.

**That capture cannot succeed while the endpoint is keyed** (observed 2026-09-05, § Endpoints).
The last archived page is from 2026-08-30 and the two tracked games were backfilled long
before, so nothing is known to be lost; a third tracked game arriving while the door stays
shut would leave the boxscore's 200-item embed and the socket as the only copies.

An empty list is archived like any other body. It is not nothing: tracking arrives days
late and per-game, so a dated "no tracking for this game yet" is how the arrival of a
burst is placed in time at all — and skipping it would mean capture deciding what to file
on the strength of what is inside it.

The boxscore embed remains partial cover by construction: if a burst fires while the
socket happens to be reconnecting, it recovers the newest 200 activities and nothing
earlier. The window is bounded because a watch is a socket that will be silent for days,
which is the dead-socket shape `Capture__CaptureAll` is kept out of production for. A game
whose status never reaches `final` is watched too, measured from its scheduled start
instead — nothing in the payload distinguishes one the provider forgot to close out from a
ghost entry, so the ghosts are watched as well and cost a quiet socket each. The gap that
remains: a burst later than `ReconciliationDays` is missed by capture entirely, and
because nothing polls the endpoint outside a watch, nothing would say so — the recovery is
a `Capture__Games` pass over the game, which is also how the two tracked finals were
backfilled.

**Ingest models these as accumulate-only rows** (`TrackingActivity`, upserted by
`BoxscoreIngestor`): an activity absent from the newest snapshot fell off the cap and is
never deleted, and a snapshot that lost the staleness race still contributes activities
we have not seen (add-only) — reconciliation does not advance the boxscore's
`source_updated_at`, so tracking can never afford to wait on it.

**Both prefixes feed those rows** (#85, part 2). `ArchiveIngestJob` polls `rest/activity/`
alongside `rest/boxscore/`, parses the `{activity[], count}` envelope, and hands the items
to the same upsert: they are the embed's field for field, so there is one mapping, not two.
Consequences worth knowing before reading a row:

- **The game comes from the key, not the body.** The envelope names no game, and an empty
  one has no item to ask, so `rest/activity/<game id>/…` is the authority. Items are
  checked against it and a mismatch is refused rather than ingested under the wrong game.
- **A page is an object.** Capture writes one object per `offset` with its own ledger
  entry, and nothing reassembles them — rows key on the activity id, so pages land
  independently and in any order.
- **The empty envelope is a clean no-op**, ahead of the game lookup: most objects under
  this prefix are `{"activity":[],"count":0}` for games in a reconciliation window, and
  they must not queue up as failures against games the index has not created.
- **`count` is not read anywhere.** It equalled the page length in every response seen, so
  "items in this page" and "items in the game" are indistinguishable — no response has ever
  needed a second page. Capture pages on the array's own length and ingest ignores the
  field entirely; a parser that guessed wrong would reject good pages.
- **Recency is the capture stamp's to decide, not the whole key's.** Both prefixes now
  write the same rows, and `rest/activity/…` sorts below `rest/boxscore/…` on the prefix
  alone whatever the stamps say — which would have frozen every embed-written row against
  the complete list and flip-flopped the rest. `ArchiveKeys.CompareCaptureOrder` compares
  the stamped filename instead. **Anything else that compares two archive keys for
  recency has the same trap waiting in it.**

A row's `snapshot_key` therefore names whichever of the two last wrote it, while the
game's `boxscore_snapshot_key` still only ever names a boxscore: a tracking list carries no
stats and never stamps the game or moves its clock.

## Upstream of the feed: TrackMan Stadium and TrackMan's own API

Two `Webhook` routes in the spec — `POST /webhooks/trackman/session` and
`POST /webhooks/trackman/activity`, "Receive TrackMan Stadium session events" / "play
activity" — settle how tracking reaches us. **TrackMan pushes to the league's stats
service directly**; it does not arrive via Presto. That is why tracking uses the
league's player ids and the league's name spellings while the boxscore uses Presto's,
and why reconciliation never advances the boxscore's `source_updated_at`: they are two
different pipelines that happen to share a payload. The `/internal/trackman/sync` and
`/internal/trackman/discover` admin routes are the operator's manual re-pull.

**TrackMan also runs its own public-facing Data API**, should we ever want the source
rather than the relay:

- Swagger UI `https://dataapi.trackmanbaseball.com/swagger/index.html`, spec at
  `/swagger/v1All/swagger.json` (105 schemas, fetched without credentials).
- Auth is OAuth 2.0 **client credentials** against `https://login.trackman.com/connect/token`.
  Unauthenticated calls return `401` with `WWW-Authenticate: Bearer`. There is no
  self-serve signup — a client id and secret are issued under a commercial agreement.
- `POST /api/v1/discovery/game/sessions` lists sessions; then
  `GET /api/v1/data/game/{balls,plays,bats}/{sessionId}`,
  `/biomech/{hitter3dpose,hittermetrics}/{sessionId}`, and media routes returning
  video/image URLs.

**Our `session_id` is a TrackMan session id.** Each activity's `activity_id` is
`<session uuid>:<play uuid>`, and `session_id` is a plain UUID
(`74aea5da-540e-4bf8-9d77-7a75846afa21`) in exactly TrackMan's key space — so we already
hold the join keys their API takes as `{sessionId}`. Presto's field names are TrackMan's,
lightly renamed (`relSpeed`→`release_speed`, `spinRate`→`spin_rate_rpm`,
`vertBreak`→`vertical_break`, `plateLocHeight`→`plate_location_height`).

What the relay drops is substantial. TrackMan's `BallDto` additionally carries induced
vertical break, zone speed, vertical/horizontal approach angles, effective velocity, the
full 9-parameter trajectory (`x0`/`v0`/`a0`, `pfxx`, `pfxz` — the Statcast release form),
per-measurement `confidence`, 3-D spin axis with **seam orientation**, batted-ball
landing distance/bearing/hang time and max height, and catcher pop/exchange/throw times.
Plus bat tracking and hitter biomechanics, which have no analogue in the feed at all.

**We do not need it.** The public activity endpoint already gives us every pitch of every
tracked game with the fields our surface uses. Log the upstream here as the escalation
path if we ever want seam orientation or bat tracking — that is a partnership
conversation with TrackMan or the league, not an integration task.

## The Presto origin is not directly reachable

Every `prestosports.com` host tested — apex, `www`, `api`, `data`, and `static` — returns
HTTP 403 with `cf-mitigated: challenge`, `server: cloudflare`, and a "Just a moment…"
Turnstile interstitial. This includes the logo asset URL that the league's own site
embeds, so it is not a wrong-path problem: Presto sits behind Cloudflare bot protection
that challenges anything without a real browser session.

**Treat that as a closed door.** Working around a bot challenge to automate access is
circumventing an access control, and it would put the project on the wrong side of a
relationship we may later want (the league is two days old; asking for a data
partnership is a live option in a way that evading their CDN is not).

The practical consequence: **`stats.womensprobaseballleague.com` is our single source,
and it has no equivalent protection** — the capture worker connects and streams without
friction. That is a real concentration risk. If the proxy changes shape, adds auth, or
disappears, there is no second path, and the mitigation is the one already in place:
archive aggressively now, so a future outage costs us new data rather than all data.

## Data quality caveats

The feed is in good shape overall — the game payload is comprehensive and every
plate-appearance outcome is correctly typed. The items below are edges to handle, not
evidence of a bad source.

**This section is the living registry of provider quirks.** When implementation work
turns up a new one, record it here — code comments cite these items by name.

**Reading the older caveats after ADR-0011 (2026-08-31).** Many of them below end with some
form of "the game quarantines" or "those lines are withheld", which was true when they were
written and describes a response the site no longer has. Read it as: the lines a
disagreement names publish the league's own figures instead of this site's, `/quarantine`
lists the game and explains the defect, and nothing is missing from any total. What each
caveat says about the *feed* is untouched, which is what this registry is for; only the
consequence sentence has aged. Entries have not been rewritten one by one, because the
observation is the durable part and the response is in the ADR.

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
2. **The provider abandons a schedule entry at first pitch and mints a new game id.**
   Superseded once per game day, and growing: the games index carried 32 entries when the
   season opened and 37 by 2026-08-09, against 30 games actually played. Shortly before
   first pitch the entry a fixture was scheduled under stops updating and a *new* `game_id`
   appears for the game that is played; the original is never touched again and reads
   `Not Started` for ever. Requesting its boxscore returns a valid ~796-byte empty shell,
   **not** a 404 — so an empty boxscore does not mean "not yet started" (see caveat 11 for
   the case where it does).

   Derived 2026-08-12 from 13,583 archived games-index snapshots plus the league's own game
   records. Seven forks are witnessed in this copy of the Archive:

   | Date | Superseded entry | The game that was played | Replacement first seen |
   | --- | --- | --- | --- |
   | Aug 1 | `mcns90grkf4vinwa` | `8alsgvzc90ypwphl` | before this copy begins |
   | Aug 2 | `gnja1cz7onrn3lmt` | `qk2oug9ikob2a1hl` | before this copy begins |
   | Aug 6 | `7e3ys466tbcontza` | `tcvtrxvuqrl488nu` | 2026-08-06T22:44Z |
   | Aug 7 | `8ohszkk3oa3uxeie` | `qik38y6p8336rqzc` | 2026-08-07T22:18Z |
   | Aug 8 | `3cqcsl5hdrdcd85s` | `dmgjo870o24ty4q8` | 2026-08-08T16:33Z |
   | Aug 8 | `r2eioirzu8zu8jfp` | `8m8qyyfytlcngh7s` | 2026-08-08T17:03Z |
   | Aug 9 | `kjjb80bc5thdl7x0` | `uqnlzivjhyjg4cj9` | 2026-08-09T21:55Z |

   **This entry used to have the direction backwards**, and it is worth saying so: it read
   as though a spurious twin appeared *beside* the real game, where in fact the original
   scheduled entry is the leftover and the game is the newcomer. Two other things it claimed
   are also not general. Orientation is not a tell — `7e3ys466tbcontza` and
   `tcvtrxvuqrl488nu` list home and away identically in the current feed. Nor is start time:
   the pairs sit 0 or 1 hour apart, the hour being caveat 22's zone artefact applied to one
   entry of a pair and not the other.

   **`v7zr9elz0xc5lqbw` (Aug 5) went `Final` in place, with no replacement ever minted.**
   "A played game always forks" is not a rule, and code that assumes it hides a real game.

   **What separates the two, in two tiers.** The league's own game records carry
   `stats_game_id`, empty until a game goes final and then naming the entry that was played:
   on the 2026-08-10 capture, 8 filled, all 8 naming a game that was played and none naming
   an abandoned entry. That is an external statement of fact and wins wherever it exists.
   For the ~3 hours before it is filled, the feed separates them itself: the replacement is
   always born carrying a newer `updated_at` than the abandoned entry's last touch, and the
   abandoned entry is never touched again. That held across all seven forks, the tightest
   margin being Aug 8's eight minutes (original last touched `16:23:57Z`, replacement born
   `16:31:53Z`). There is a window of roughly 30–50 minutes in which both entries read
   `Not Started`; `updated_at` separates them throughout it.

   `SupersededEntries` holds both tiers, `SupersededEntryResolver` runs them on every
   games-index and league-records ingest, and the site renders the game rather than both
   entries (ADR-0006, issue #16). The mapping can only be computed once the entries are
   saved, so a games-index ingest commits the rows and the mapping together — otherwise a
   reader served between the two sees both entries of every fork, which is the shape this
   caveat exists to hide (issue #110). Consequence for the league's game records: excluding
   superseded entries from the date-and-teams candidate set is what removes the ambiguity
   that used to cost a real game its stadium and ticket line for the hours between first
   pitch and finality — `LeagueGameIngestor` treats an ambiguous match as no match, and the
   abandoned twin was always in the set.
3. **Blank team fields — folded into caveat 2 above, and still load-bearing on its own.**
   `gnja1cz7onrn3lmt` is not a separate phenomenon: it is the Aug 2 superseded entry, which
   additionally lost its team *names* and then, from 2026-08-03T16:35Z, its team *ids*
   (everything else intact, still `Not Started`). An id-less entry can't key a team upsert,
   so `GamesIndexPayload.Parse` skips it; a previously ingested version of the game keeps its
   last state, which is why the superseded-entry grouping reads team ids from the stored row
   rather than from the payload.

   **Blank names are not confined to that entry and do not imply a bogus one.** Three of the
   entries serve blank team names, and two — `7e3ys466tbcontza`, `8ohszkk3oa3uxeie` — keep
   their team ids while doing so, one blanking a single side (`away_team_name` set,
   `home_team_name` empty). So the skip rule stays keyed on the ids, which is the only field
   a team upsert needs; names are recovered from the team records regardless
   (`TeamNames.ShouldReplace` never downgrades a real name to a blank).
4. **`/v1/teams` standings are dead.** `wins`, `losses`, `ties` are all `0` and `record`,
   `streak`, `conference_record`, `color`, `division` are empty strings — even after a
   completed game. Live records appear in `boxscore.teams[].record` instead. Don't trust
   that collection.

   **But standings are served properly elsewhere** (found 2026-08-09):
   `GET /v1/seasons/<sid>/standings` returns ranked teams with W/L, winning percentage,
   games behind, runs for/against, run differential, home/away splits, last ten, and
   streak — plus the metadata that matters for us: `provisional`, `source_through`,
   `calculation_version` (`baseball-v4` as of 2026-09-05, `baseball-v3` when this was
   written; the payload's shape and field names are unchanged), `tie_policy` (`mlb`), and
   **`tiebreak_policy: "unresolved"`**. That last field is the league's own admission,
   in machine-readable form, that no tiebreaker has been published — the same conclusion
   we reached independently, and a better thing to cite than our own reasoning.

   **Adopted the same day.** The site's standings are this endpoint now, computed nowhere
   (`StandingsPayload` → `StandingsIngestor` → the home page), and the ordering is the
   provider's array order rather than anything sorted here — the payload from
   2026-08-09T02:14:34Z ranks Boston and New York 3rd equal and lists Boston, 13 runs
   worse on the differential, first. No sort we could write reproduces that, which is the
   point: `tiebreak_policy` is `unresolved`, so any secondary key would be this site
   inventing a seeding again. Capture polls it every five minutes per season, keyed off
   the `season_id` already in the schedule, and archives it under
   `rest/standings/<sid>/<stamp>.json`.

   Modelled: `rank`, `tied`, W/L/T, `winning_percentage`, `games_behind`,
   `run_differential`, `source_through` (the staleness guard), and the array position.
   Unmodelled and only in the Archive: `runs_for`/`runs_against`, `hits_for`, `errors`,
   `team_lob`, `games_played`, home/away splits, `last_ten`, `streak`, `logo_url`,
   `team_url`, and the season-level `provisional`/`tie_policy`/`calculation_version`.
   Nothing renders them yet; a table that wanted a streak column has them a snapshot away.
5. **Venue context is hand-typed per event, mostly blank, and inconsistent when filled.**
   (Updated 2026-08-07; originally "`venue` is empty".) `presto_data` carries `venue`,
   `address`, `city`, `stateCountry`, `zipCode`, `timeZone`, `timeZoneDisplay`, and the
   proxy's top-level `venue` passes the first through. As of Aug 7, 4 of 33 entries have
   any venue at all, and no two agree: `Robin Roberts Stadium` vs `Robin Roberts`,
   `1415 E North Grand Ave.` vs `1415 N Grand Ave E`, `Il` vs `Illinois`, zip present or
   absent — for a league that plays every game of the season and postseason in the one
   stadium. `timeZone` is `America/New_York` on unfilled entries (a Presto default, not
   a fact — Springfield IL is Central) and `America/Chicago` on filled ones, so don't
   render local times from it. It is not inert, though: the provider renders
   `scheduled_start` through it, which is why that field is an hour early on the entries
   carrying the default (caveat 22). Ingest stores the strings verbatim on the game
   (`Venue`/`VenueAddress`/…/`TimeZone`), each snapshot's values under that snapshot's
   provenance stamp — a later blank overwrites, because holding one snapshot's venue
   under another's key would break the stronger promise (CONTEXT.md, "Provenance") and
   the Archive keeps the older bytes regardless. No venue field has in fact ever changed
   across the 5,653 archived snapshots.

   **Resolved as of #76, from the other provider.** The league's `wpbl_venue` record names
   the stadium once, completely and consistently (§ "The league's game records"), and each
   league game record points at it by post id. That is what a box score renders —
   `Game.LeagueVenue` — and none of the fields above is rendered anywhere. They stay
   ingested regardless: they are what the feed said, and a season where the feed starts
   filling them in properly is one where they matter again.

   Alongside them, `presto_data.eventType` carries flags; four are modelled
   (`IsWeatherDelay`, `IsPostSeason`, `IsSuspended`, `IsNoContest`) and the rest are
   constants across all 33 games — `isOverall`/`statsCount` true for every entry,
   `isConference`/`isDivision`/`isNational`/`isRegional`/`isNeutral` false for every
   entry — so they distinguish nothing and stay in the Archive only. Same for `notes`
   (modelled, empty everywhere so far), `tba` (false everywhere), `ranks` and `links`
   (empty), and `startDateTime`/`lastUpdatedDateTime`/`timeZoneDisplay` (redundant with
   fields already stored). `eventTypeCode` was in that list until 2026-09-05 and is not
   redundant any more — caveat 52 registers it and `eventTypeDescription` beside it, and
   says what changed.

   The feed carries no stadium *features* anywhere — no surface, no dimensions, no
   outfield depth — and no weather beyond the status prose and `eventType.isWeatherDelay`
   (see caveat 16); no attendance, no umpires, no game duration. Of everything issue #55
   hoped for, venue strings and TrackMan are what actually exists. Note the league plays
   every game of the 2026 season *and postseason* at Robin Roberts Stadium, so per-game
   venue is a constant the feed happens to report badly rather than a real variable.
6. **Everything numeric is a string.** Parse defensively.
7. **Names with diacritics are corrupted upstream.** The Boston pitcher renders as
   `Ma��ka Dumais` — two U+FFFD replacement characters where one accented
   character belongs, the signature of a UTF-8 sequence decoded as single bytes. Almost
   certainly "Maïka Dumais". This appears **identically in the REST boxscore and the
   websocket frames**, so it is baked in upstream of the proxy, not a transport artifact.
   Capturing more carefully cannot fix it — a reference site needs a curated
   name-correction table, and player identity should key on `players[].id`, never on name.
   She is currently the only affected player in the whole archive. `PlayerNameCorrections`
   holds the correction and `Display` applies it at render, to player rows (by
   `players[].id`) and to the prose the feed composes around names (`plays[].narrative`,
   by exact string). Nothing upstream of rendering is touched: the archive and the
   database keep the provider's bytes, so play-by-play derivation still joins
   `plays[].batter_name`/`pitcher_name` to the roster on the corrupted-but-consistent
   string the feed uses as its only link between the two. The editable, authenticated
   curation layer is issue #14; this is the one-entry stopgap ahead of it.
8. **Zero-valued stat keys are omitted.** Per-player `hitting`/`pitching` objects carry
   only nonzero counting stats (plus precomputed rate stats): a batter who never walked
   has no `bb` key, and a pitcher who faced six batters over two perfect innings has no
   `h`, `r`, `er`, or `bb`. An absent key means 0, so ingestion must default rather than
   error, and a boxscore line alone can't distinguish "zero" from "not tracked" — full
   derived completeness comes from play-by-play (the PBP derivation ticket).
9. **Bench players who never appeared have `id: ""`.** They arrive with `name`,
   `uniform`, `bats`/`throws`, but an empty `id`, empty `position`, `spot: "0"`, and no
   stat sub-objects. There is nothing to key on, so boxscore ingestion drops them; the
   player universe only accumulates players who actually appear. (`starters[]` entries
   carry no ids either — only name/uniform/position/spot.)
   **The stat-line half of that rule is not safe.** For twenty-two minutes after the
   2026-08-07 game went final (`qik38y6p8336rqzc`, snapshots `20260808T020354Z` through
   `20260808T022557Z`) Peyton Coria arrived with a full pitching line and `id: ""` — the
   provider published her stats before it assigned her an id, then healed. So an id-less
   entry may carry stats, and treating that as impossible is a trap in both directions:
   throwing blocks every later snapshot of the game behind a defect that resolves itself,
   and dropping it silently hides a real line. Parsing keeps such entries off the roster
   (still nothing to key on) and lists them on `BoxscoreTeam.UnidentifiedPlayers`, which
   reconciliation reports — the game quarantines until the id arrives.
10. **`so` is total strikeouts; `kl` is the looking subset.** Verified against the
    2026-08-02 SF@BOS play-by-play: away narratives show 4 strikeouts (3 looking,
    1 swinging) against totals `so: 4, kl: 3`; home shows 6 (4 looking) against
    `so: 6, kl: 4`. Render `so` as the box score SO column; don't add them.
11. **Every unplayed game serves an empty-shell boxscore.** Not just superseded entries
    (item 2):
    the boxscore endpoint returns a ~786-byte shell for any `Not Started` game — teams
    carry empty `id`/`code`/`record` and null `line`/`players`/`starters`, and the
    capture worker archives these on every poll. A shell is not an error and carries
    nothing to ingest; skip it without marking the game as having a box score.
12. **Team naming is inconsistent across records, and boxscores are the best source.**
    The games index mixes real franchise names ("New York Heights"), Presto's internal
    `<City> WPBL` form (also used by `presto_data.rpi.teamName`), and outright blanks —
    sometimes for the same team id across entries. Boxscore `teams[].name` carried the
    real franchise name in every snapshot observed so far. Identity must key on team id;
    display names upgrade placeholder → real and never downgrade (`TeamNames.ShouldReplace`).
13. **`pitch_events[]` is derived, and its labels are wrong for two of the six codes.**
    Each play's `pitch_events` is exactly its `pitch_sequence` string re-encoded one entry
    per character (verified across all 502 archived games with plays: codes concatenate
    back to the string, numbering is contiguous) — it adds no information. The proxy's
    `type`/`description` enrichment mislabels `P` as `pitchout` (~24.8k occurrences,
    absurd) and leaves `K` as `unknown`. Verified against outcomes: `P` terminates every
    ball-in-play event and never appears mid-sequence, so it means **ball put in play**;
    `K` ends every called-third-strike strikeout, so it means **called strike** (`B` ends
    every walk, `S` ends swinging strikeouts). Full map: `B` ball, `K` called strike,
    `S` swinging strike, `F` foul, `P` in play, `H` hit by pitch (192 occurrences, matches
    the 192 `hit_by_pitch` events exactly). Trust the code characters (`PitchCodes` owns
    the mapping); discard the proxy's labels.

14. **`runs_scored` excludes a home-run batter's own run.** A solo homer play carries
    `runs_scored: 0` (verified: `Denae Benites homered to center field, RBI` in
    `8alsgvzc90ypwphl`); the field counts *runner* scores, i.e. narrative `X scored`
    clauses, only. Derive runs from the narrative plus the batter's trip on a homer;
    the derivation validates `runs_scored` per play against the derived runs the field
    counts — which, per the extension below, is not the same set as the derived runs.

    **Extended 2026-08-15: the rule is the verb, so a steal of home is missed too.** The
    exclusion is not a home-run special case — `runs_scored` counts the narrative's
    `X scored` clauses literally, and a run whose clause does not contain that word is not
    counted. `Lexi Hastings stole second; Beth Greenwood stole home.` (`20f8lv4g5kfttfg1`,
    play 32, bottom 3) carries `runs_scored: 0`, while the same payload gives Boston a run
    in that inning in `line[]` and Greenwood `r: 1, sb: 1` with no RBI anywhere in the
    half. The feed is not wrong about the run, only about the field — and it is wrong
    about it consistently: a run that *does* carry the verb is counted even when it is
    neither batted in nor earned (`Jua Park stole third, scored on an error by c,
    unearned.`, `qik38y6p8336rqzc`, caveat 15, counted). So the per-play check in
    `GameDerivation` must compare against *runs whose clause says `scored`* rather than
    against runs, which is what the home-run branch already does and what the `stole home`
    branch did not. First occurrence in the season, and the only one so far: no other
    final game contains the phrase `stole home`. **`is_scoring_play` is no help here**: it
    is the same verb rule wearing a boolean — on play 32 it is `false`, and across the
    whole final snapshot it equals `runs_scored > 0` on every play (12 scoring plays, zero
    disagreements), so it shares the field's blindness and cannot discriminate.
15. **Play narratives follow a strict clause grammar.** Clauses are joined with `"; "`;
    the first clause is the batter (or lone runner) clause, ending with a
    `(balls-strikes CODES)` pitch annotation on pitch plays; RBI arrive as `, RBI` or
    `, N RBI` in the batter clause; runs as `X scored[, unearned]`; earned/unearned is
    explicit in the narrative and matches official per-pitcher `er` when runs are
    charged to the pitcher who let the runner reach (verified across every archived
    final game). The derivation parser (`GameDerivation`) treats any unrecognized
    clause as a quarantining problem — extend its grammar deliberately, never loosely.
    Forms added since: a pickoff ruled as caught stealing, `Rakyung Kim out at second
    p to 1b, picked off, caught stealing.` (first seen 2026-08-06, `tcvtrxvuqrl488nu`,
    `event_type: caught_stealing`) — the runner is charged a CS, and the clause must be
    matched whole or the CS lands on a phantom name.
    Two more from 2026-08-07 (`qik38y6p8336rqzc`), both showing that **a clause can carry
    two events and that the second one can hide inside the first's name group**:
    `Jua Park stole third, scored on an error by c, unearned.` is a steal *and* the run it
    led to, so steals are now matched before runs — matching the run first stops the lazy
    name group at that inner ` scored` and credits "Jua Park stole third," to a phantom,
    losing the runner her SB and her R and leaving the run uncharged to any pitcher.
    `Maggie Foxx singled down the lf line, out at second lf to ss (1-1 BK).` puts the
    batter's out *in the batter clause*, not in the trailing runner clause an out normally
    arrives in: the hit still counts and so does the out, and missing it leaves the
    half-inning an out short for every play after it — which surfaces as a run of
    `outs field says N but N-1 were derived` problems rather than as anything naming the
    play that caused it.
    Two more from 2026-08-08 (`dmgjo870o24ty4q8`, `8m8qyyfytlcngh7s`) closed the family off
    (#79). `Denver Bryant out at third c to 3b, caught stealing.` is the pickoff clause
    above **without** the `picked off,` in the middle, so that phrase is optional; without
    it the clause falls through to the plain runner-out branch, which counts the out and
    drops the CS. `Jaida Lee advanced to third, scored on an error by lf, unearned.` is the
    advancement counterpart of the steal-then-scored shape and needs the same treatment —
    matched before the run, with the run credited to the runner the clause opens with.
    The parser now states the invariant behind all five rather than patching each shape:
    a shared `Name` group that cannot span `stole`, `advanced to`, `out at`, `picked off`,
    `caught stealing` or `scored`. **The guard alone is not a fix.** It says where a name
    ends, not who gets the stat: on its own it stops the two-event clauses matching at all,
    so the stat lands on nobody instead of on a phantom and the game still quarantines
    (measured 2026-08-09 — it made `dmgjo870o24ty4q8` worse, breaking a team run total the
    phantom had kept intact). Every new two-event clause shape still needs its own branch,
    and the guard costs one detector to buy the invariant: an unhandled two-event clause
    used to announce itself as a phantom name in a reconciliation discrepancy, and now
    quietly matches the first event's branch and drops the second. Nothing in the archive
    is in that state today (checked 2026-08-09: no `advanced to …` clause carries a second
    `out at` / `caught stealing` / `picked off` event), but the next one will surface only
    as a stat that does not add up.
    It arrived that night. `uqnlzivjhyjg4cj9` (2026-08-09) has two:
    `Kate Blunt advanced to second, out at third rf to ss.` and
    `Edith De Leija advanced to third, out at home rf to c.` — an advancement carrying an
    out rather than a run, the one combination of the family that had not turned up. It
    surfaced exactly as predicted: not as anything naming those two clauses, but as a run
    of `outs field says N but 0 were derived` on the plays after them and a pitcher two
    outs short. The parser no longer takes a branch per shape — the trailing event of a
    two-event clause is now re-read under the runner's own name, so it reaches whichever
    branch it would have arrived in as a clause of its own, and the next combination
    (advanced-then-caught-stealing, say) is already handled. The alternation that finds
    that trailing event is the set of clause-opening verbs rather than a catch-all, so a
    modifier like `advanced to second on a wild pitch` is still left alone.
    The other half of "the guard is not a fix" arrived 2026-08-12 (`rr37bu1ieptkbzhp`,
    #101): `Ashton Lansdell out at first ss to 2b.` and `Skylar Kaplan out at first 1b to
    p.` are **batting** outs — an ordinary play, `event_type: out`, `is_hit: false` —
    wearing the same `out at` clause a runner thrown out on the bases wears. The name guard
    is right that no name spans `out at`; what it does not say is whose clause it is, so
    both plays arrived at the pure-baserunning branch and the batter lost her AB and the
    pitcher her BF (four discrepancies, all off by one, pairing batter with pitcher). The
    discriminator is positional and on the play itself: a batting out is the **leading**
    clause and its name equals `batter_name`, while a baserunning out **trails** a clause
    of the batter's and names somebody else (`Andreanne Leblanc reached on a fielder's
    choice; Jill Albayati out at third p to ss to 3b.`, same game). Expect the shape on
    most game days — it is unremarkable baseball and had simply not been archived before.

    **A fielding credit can end in `to p`, which is also how a pitching change ends.** First
    seen 2026-08-16 (`ppkwakaltuvio20t`, play 71, top 5): `Suzuka Yamamoto singled to
    shortstop, advanced to second, RBI (1-0 B); Maïka Dumais advanced to third; Raine
    Padgham advanced to third, out at home c to p; Ticara Geldenhuis scored.` The third
    clause is the advanced-then-out shape of `uqnlzivjhyjg4cj9` above, with the throw going
    catcher to pitcher, so it ends `… out at home c to p` — character for character the tail
    of the roster-move form in caveat 1 (`Jacqui Reynolds to p for Rakyung Kim.`, `Katherine
    Murphy to lf.`). Nothing here is malformed: both forms are exactly as documented, and the
    last token of a fielding credit is drawn from the same position vocabulary (`p`, `c`,
    `1b`, `2b`, `3b`, `ss`, `lf`, `cf`, `rf`) that a roster move ends on. So any matcher for
    `<Name> to <position>` that may start mid-clause will read a whole runner clause as an
    incoming player's name. Two things separate the forms and both should be relied on: a
    roster move is a play's **whole narrative**, never a trailing clause of a batter's play,
    and no name spans an action phrase.

    Both are now enforced (#147): `GameDerivation` reads no roster move off a play that is
    not one outright — `event_type: unknown`, a single clause, no pitch annotation, which
    holds for all 127 roster moves in the Archive — and the substitution pattern carries the
    shared name guard #79 gave every runner pattern and left off this one. The failure was
    the good kind: the phantom was refused at the mound rather than absorbing a stat, so it
    announced itself as one discrepancy instead of a run of quietly wrong numbers. It still
    cost the whole game, because a disagreement that names no player quarantines.

    **The collision is common; only `to p` is loud.** Sweeping the Archive on 2026-08-18 for
    runner clauses of this shape turns up 32 across 13 games — `Hyeonah Kim out at second ss
    to 2b`, `Diana Ibarra out at home p to c`, `Skylar Kaplan advanced to third, out at home
    lf to 3b to c`. All 32 were reaching the substitution matcher and being taken for lineup
    moves. Most did no harm: a move to anywhere but the mound is only asked whether the name
    it carries is the pitcher standing on it, and a phantom never is. A throw that ends at
    the pitcher is the one that reaches the branch needing a roster, and that branch says so.

16. **`status` is prose, and finality can hide behind a delay.** A game that ended after a
    rain delay reads `Final - Weather Delay` — it is both final and a delay, and it stays
    that way forever. Any status rule that treats "delay" as "live" (as `tools/capture.py`
    does) therefore holds a websocket open on a finished game indefinitely; `Schedule.IntentFor`
    checks finality first for that reason. Match on `final`/`complete` before anything else,
    and never assume the status vocabulary is closed. Note what finality does *not* mean:
    it ends live capture, not listening — tracking reconciles days later, so a final game
    is still watched on a slower footing (§ TrackMan, #68).
    *Update 2026-08-06:* "forever" lasted five days — the status then flipped to plain
    `Final`, while `eventType.isWeatherDelay` stayed `true`. The flag, not the prose, is
    the durable record that a delay happened. (The quirk-16 bug in `tools/capture.py`
    accidentally paid for itself first: the socket it wrongly held open on this "finished"
    game is the only reason innings 1–2 of its TrackMan burst were captured — see
    § TrackMan.)
    *Update 2026-08-12:* the "watch a final game for reconciliation" rationale is largely
    gone — nothing has reconciled since Aug 2, so watching a final game buys nothing at
    present (§ TrackMan, caveat 27).
17. **The feed misspells names the league spells correctly.** Beyond the mojibake of
    caveat 7, the stats feed and the league's own WordPress records disagree on ordinary
    spelling: `8alsgvzc90ypwphl` has "Maggie Fox" where the league has "Maggie Foxx",
    same `stats_player_id`. So the corruption is not confined to diacritics, and a
    name-correction table sourced by hand will always trail. The league's
    `wpbl_player` records are the better naming authority and join on player id exactly
    (see below) — prefer them over the feed for display names, and keep the feed's bytes
    in the archive and the database as always. Done: `Display.PlayerLabel` renders
    `Player.LeagueName` when the directory has a record, and falls back to the curated
    `PlayerNameCorrections` when it does not. "Has a record" includes every other id the
    feed minted for the same woman, through the alias table of caveat 53 — before it,
    the record reached one id of hers and the misspellings lived on in the rest.
18. **The league's `birthdate` field holds two formats.** The same ACF field is stored as
    `19970730` for some players and `2003-01-16` for others — both in `value`, both in
    `value_formatted`, no marker distinguishing them. `simple_value_formatted` renders the
    first as `1997-07-30` and so hides the split rather than resolving it. Parse both
    exactly; anything that parses as neither is not a date worth publishing an age from.
19. **The four social fields are free text, and a third of what is in them is not a
    handle.** They look like URLs but are typed by hand: `https://instagram.com/Rosi del
    Castillo` (a display name, and not a valid URI), `https://x.com/@-` (a placeholder),
    `https://www.youtube.com/watch?v=…` (a video, not a channel), `Raineferiapadgham` (a
    bare word that could be either). Nothing upstream validates them, so anything rendered
    as a link has to be reduced to a plausible handle first and dropped otherwise — a dead
    link on a player page is worse than no link. `PlayerDirectoryPayload.Social` is that
    rule.

20. **The tracking list is a 200-item window, and reconciliation doesn't touch the
    boxscore clock.** (Half-superseded 2026-08-09: the window is real but it is only the
    *boxscore embed*; `GET /v1/games/<id>/activity` serves every activity, so the window
    is an inconvenience rather than a data loss. The `source_updated_at` half below still
    stands and still governs ingest.) `boxscore.tracking_activity` serves at most the
    newest 200 activities (both tracked games: exactly 200, starting mid-game), and a
    payload whose
    tracking changed carries an unchanged `source_updated_at` — the reconciliation that
    adds tracking days after finality does not advance it. So that clock, which ranks
    every other part of a boxscore, cannot rank tracking at all: two snapshots days
    apart routinely carry the same one. Consequences for ingest, all in
    `BoxscoreIngestor.UpsertTrackingActivitiesAsync`: tracking rows accumulate and are
    never deleted for being absent from the newest snapshot; a snapshot that loses the
    staleness race still contributes activities not yet seen; and which of two snapshots
    is newer is settled by **the Archive key**, which is a capture stamp and therefore
    monotonic, never by `source_updated_at`. Full recon in § TrackMan; capture-side gap
    is #68, the ws-held early innings are #69.
21. **Tracking names disagree with boxscore names, by design of neither.** Tracking
    activities carry `"Last, First"` names using the league's spellings (`Foxx, Maggie`
    where the boxscore says `Maggie Fox`, caveat 17), plus corruption of their own
    (`Sato, Ayami Sato`). Player identity joins on `pitcher_id`/`batter_id` — Presto
    ids, same key space as `players[].id` — and treats every name field as display-only
    decoration from whichever source wrote it.
22. **`scheduled_start` is an hour early on most of the schedule.** The provider stores a
    start as a wall clock plus the event's `presto_data.timeZone` and renders the two into
    the instant it serves — and that zone is part of the hand-typed venue context nobody
    filled in (caveat 5), so it is `America/New_York` on 29 of 33 entries while every game
    is played in Springfield, Illinois, which is Central. An entry meaning 6:30 pm comes
    back as `22:30Z`, one hour before first pitch. (`presto_data.startDateTime` is the
    same wall clock without the zone, and `scheduled_start` is it with a `Z` appended, so
    the two agree and neither is right.) The archive settles it against real play. The game of
    2026-08-06 — Eastern-tagged, scheduled `22:30Z` — was captured across 29 unbroken
    snapshots from `22:44Z` to `23:40Z`, roughly two minutes apart, and `plays` is empty in
    every one; the first play lands at `23:40Z` and the bottom of the 1st at `23:45Z`. The
    game of 2026-08-05 — Central-tagged, scheduled `23:30Z` — had three plays logged by
    `23:45Z`, an ordinary quarter-hour half-inning after its stated start. So the
    Eastern-tagged entry began an hour after it claimed and the Central-tagged one began
    when it said; the four Central-tagged entries are correct as sent. Tracking cannot
    arbitrate this despite being the only *actual* clock the feed exposes (§ TrackMan): the
    one tracked game archived is the weather-delayed opener, and its 200-item window
    (caveat 20) starts in the 4th. The league's own site can, and does, for the whole
    schedule at once: its `wpbl_game` records carry `game_time` and `game_timezone`
    (§ The league's game records), and against those 33 published starts the corrected
    value agrees on **33 of 33** where the feed's own agrees on 4 — the same 4 whose
    entries name the venue's zone. That is the check that closes this, not an inference
    from two games. Ingest re-stamps the wall clock in the venue's zone
    (`ScheduledStartCorrection`, issue #73) and stores the provider's zone string beside it
    unchanged. **As of #76 that correction is the fallback rather than the answer**: where
    the league's own game record has been ingested for a game, its stated start wins
    outright (`GameStart.Resolve` holds the precedence, `Game.LeagueStart` the value). The
    two agree 33 times out of 33, so this changes no rendered time today — what it retires
    is the assumption underneath the correction, which is that every game is played in one
    Central-time stadium. That is true of the inaugural season and is not a rule.
    **Capture applies the correction too, as of #75** — `Schedule.Parse` reads the entry's
    zone and re-stamps the start, so the two windows it measures from a start when
    `completed_at` is absent (the 8-hour stale cutoff and the reconciliation watch on a
    game that never goes final) run from the real start instead of closing an hour early.
    It keeps the served value beside the corrected one and leads *whichever comes first*
    by its 45 minutes, so connecting stays as early as it was: the correction is a curated
    fact about a one-stadium season, and the day it is wrong about an entry it is wrong an
    hour late, which is the one direction that costs frames. It stays the tolerant parse it
    has to be as well: it holds the
    irreplaceable half of the pipeline (ADR-0003), so a zone that is missing, of the wrong
    JSON type, or unknown to the tz database leaves the served instant standing, and the
    one case the correction deliberately throws on — the *venue's* zone failing to
    resolve, which must never pass silently at ingest — is caught rather than inherited.
    An hour of wrong window costs nothing; a schedule parse that can fail costs frames.
    `tools/capture.py` keeps the raw read in `should_capture`, being retired under #54.
    `completed_at` needs none of this: it is a real event clock, matching to the second the
    `source_updated_at` of the snapshot that turned the game Final.
23. **A game's status goes "In Progress" about three quarters of an hour before anyone
    pitches.** Both games captured from before first pitch flipped out of "Not Started"
    around `22:45Z` — 45 and 46 minutes before their first logged play — and then sat in
    "In Progress - Top of 1st" with an empty `plays` through the whole pregame. The flip is
    a pregame state, not a start, so it can date nothing; `plays` appearing is the earliest
    honest signal that a game is under way, and it lags real time by a couple of minutes.

24. **A substitution row published with an empty narrative freezes `pitcher_name` on the
    outgoing pitcher.** The field is populated from the substitution narratives, so a
    blank one leaves it stamping the arm that has already left, and every plate appearance
    after it is credited to the wrong pitcher. In the 2026-08-07 game (`qik38y6p8336rqzc`)
    the official boxscore credits Peyton Coria 2.0 IP over 11 batters faced while no play
    carries her as `pitcher_name` and no narrative mentions her — because sequence 44, the
    row announcing her, is the only blank narrative in the game. Three rows earlier,
    `Kelsie Whitmore to cf.` is independent proof on its own: a pitcher who moves to
    centre field is not pitching what follows, whatever `pitcher_name` says. **The plays
    are all present** — only the name on them is wrong — so this is derivable, and
    `GameDerivation` tracks the pitcher of record instead of reading the field: a
    fielding-position clause vacates the mound when it names the current pitcher, `to p`
    fills it, and a mound vacated with nobody named takes the next arm in the boxscore's
    `appear` order (caveat 29). The substitution narratives around it are garbled too:
    `Niki Eckert to p for Jua Park.` names a position player who never pitched, and
    `Rosi del Castillo to p.` repeats the change before it — so the grammar has to
    tolerate a repeat naming the pitcher already on the mound.

    The signature to look for is a pitching line in the boxscore that appears in no play.
    Note that snapshots taken before the provider publishes the reliever are self-consistent
    in the other direction: this game's boxscore credited Whitmore all five innings and
    listed three Firebells pitchers as late as the `02:01:54Z` capture, and carried Coria
    and four pitchers two minutes later — **with `source_updated_at` unchanged at
    `01:56:16Z` across the two**, so that clock cannot rank them (caveat 20's half-life,
    now seen on stat lines and not just tracking). An early snapshot of a game like this
    reconciles under the old reading and quarantines under this one. The last snapshot is
    the game.
25. **The pitcher of record is revised after the game is final.** In `dmgjo870o24ty4q8`
    (2026-08-08) the `win` moved from one Boston pitcher to another and the `loss` moved
    between two New York pitchers, published at `2026-08-09T02:14:34Z` — **+4h56m past
    `completed_at`**, with no other field in the payload changing. The decision itself is
    a scorer's judgement, so this is a correction rather than a data defect, and it is the
    clearest evidence so far that *substantive* post-final revision is real and not just
    the cosmetic diacritic repair of caveat 7.
    Two consequences. First, `source_updated_at` moving on a final game does **not** mean
    the play-by-play changed; diff before concluding anything, and never assume a
    revision fixes what you were waiting on (both revised quarantined games on 2026-08-09
    were revised in ways that touched no quarantine reason). Second, we are immune to this
    one by omission: `BoxscorePayload` reads `appear`, `ip`, `h`, `r`, `er`, `bb`, `so`,
    `bf`, `hbp`, `hr` and no decision fields, and team W-L in the standings is derived
    from scores. **If pitcher W/L/SV is ever added to the site it becomes mutable data
    days after a game ends**, and re-ingest must be able to move a decision off a pitcher,
    not only onto one.
26. **A substitute who entered but never completed a plate appearance still gets a stat
    object, and it is explicitly zero.** The counterpart to caveat 8, which says
    zero-valued keys are omitted: they are omitted *within* an object, but a player who
    did nothing measurable still carries `hitting` with `ab: "0"`, `h: "0"`, `r: "0"`,
    `rbi: "0"` and the rate strings. Four of the 32 players in the 2026-08-02 SF@BOS
    boxscore (`qk2oug9ikob2a1hl`) are in this state — two relief pitchers who batted in
    the order and two late defensive substitutes. They are not caveat 9's bench players:
    those have `id: ""` and no stat objects at all, and are dropped at parse.
    The consequence is that **"has an official line" does not mean "took part"**. Anything
    reasoning about a player's absence from the derived lines has to test the official
    line for content rather than existence, or every one of these reads as a stat line we
    failed to publish (`WithheldLines`, issue #80).
27. **Tracking is present on 2 games in 8, and absence is permanent, not pending.**
    TrackMan activities exist only for `8alsgvzc90ypwphl` (Aug 1) and `qk2oug9ikob2a1hl`
    (Aug 2). Every Final since — six consecutive games as of 2026-08-12 — returns
    `count: 0` from `/v1/games/<id>/activity` and an empty `boxscore.tracking_activity`,
    while carrying a complete `plays[]` of 89–111 entries. So a game ingesting cleanly
    tells you nothing about whether it has tracking, and the two are independent enough
    that no derived figure may assume both. This supersedes the old reading that a
    tracking-less game was merely awaiting reconciliation: the lag was ~2 days for both
    tracked games, and the untracked ones are now 7 days out. **Treat tracking as an
    optional per-game extra**, the rare case rather than the norm — anything built on it
    degrades to nothing for most of the season, and a "no tracking yet" state should not
    imply data is coming. Verified from outside our pipeline (§ TrackMan); code that
    consumes tracking must not present emptiness as a loading or pending state.

28. **Extra innings open with a runner placed on second, in a clause that carries two
    names.** First seen 2026-08-09 (`uqnlzivjhyjg4cj9`), the first archived game to go
    past seven. Each extra half opens with its own play — `event_type: "unknown"`, no
    pitch events, `runs_scored: 0` — reading
    `Elodie Ciamarro London Studer placed on second (0-0).` The clause names **the batter
    due up and then the runner**, in that order and with nothing between them, so it must
    be read against `batter_name` and that prefix taken off; matched whole it invents a
    two-woman name no roster has. The bases fields confirm the reading: the next play
    carries `second_base: "London Studer"`. Both of this game's placements name a runner
    who is not the batter, and one of them (`Kate Blunt Hyeonah Kim placed on second`) is
    a woman who entered as a substitute one play earlier, so the runner cannot be inferred
    from the previous half-inning's last out either — read the clause, not the rule.

    The placement is **not a plate appearance and not a time on base**: it adds nothing to
    either line. Its whole stat consequence is the run, and it is the one case where
    earned/unearned is not in the narrative — the tiebreaker rule says the placed runner's
    run is charged to the pitcher who starts the inning but never earned, and the feed says
    it only in the official `er`. Verified against the official box score in this game:
    Kate Blunt `r: 2, er: 1`, Claire O'Sullivan `r: 1, er: 0`, both with the placed run in
    the `r` and out of the `er`. This is the sole exception to caveat 15's rule that
    earned/unearned is explicit in the text.

    The placement also **ends the assumption that a baserunner was put on base by a
    pitcher**. Before this the responsible-pitcher table only ever grew by someone
    reaching, so a stale entry was harmless; here London Studer was already in it from
    reaching against Paloma Benach in the 5th, and with the placement unread her 8th-inning
    run went to a pitcher who had left the game three innings earlier — a wrong number that
    reconciled as `derived 1, boxscore 0` against a name far from the play that caused it.
    The table is now cleared between half-innings, which is true independently: nobody is
    on base across one.
29. **A pitcher's `appear` is her appearance index, not a count**, and sorting a team's
    pitchers by it reproduces the order they take the mound. Checked across three games
    and six team-sides (`8alsgvzc90ypwphl`, `qk2oug9ikob2a1hl`, `qik38y6p8336rqzc`) —
    every side matches the order the plays name, and the only side that disagrees is the
    one whose plays are missing a name (caveat 24), where the missing arm sits in exactly
    the slot `appear` puts her. **The order includes arms who faced nobody**: in
    `qik38y6p8336rqzc` Niki Eckert is `{"appear": "3"}` with no `ip`, announced at
    sequence 74 and replaced at 75 without throwing a pitch. So the order answers "who is
    next" and never "who pitched"; it is the successor rule of caveat 24 and nothing more.
    It is also not authoritative over a narrative that names a pitcher outright — in
    `8alsgvzc90ypwphl` the last play of the game is `Maggie Fox to p.`, an `appear: 2` arm
    returning after the `appear: 3` one, with the game over before she faces anyone.
30. **A final boxscore settles in stages over the following minutes, and a snapshot taken
    inside that window is wrong rather than early.** Found 2026-08-12 by running the
    reconciliation suite over every archived snapshot rather than one per game. Two games
    have windows, and both are the same shape — a relief appearance arriving in pieces:
    - `qik38y6p8336rqzc` (2026-08-07), the game of caveats 24 and 29. At
      `source_updated_at 01:55:36` the game is `complete: true` with 88 plays and Peyton
      Coria's relief stint **absent from the boxscore entirely** — her outs are in the
      play-by-play and her line is not there, which is `derived 6, boxscore 0` against the
      pitcher the successor rule hands the unnamed stint to. At `01:56:16` a 89th play
      appears and so does her line, `ip: "2.0"`, with `id: ""`. At `02:01:58`, roughly six
      minutes after the game ended, she gains her real id and the game reconciles. 17
      archived snapshots fall inside that window.
    - `uqnlzivjhyjg4cj9` (2026-08-09). Paloma Benach carries `ip: "2.2"` and `id: ""` from
      the first final snapshot; the id arrives about 14 minutes later. 7 snapshots inside.
    Both are named here by **game date**, as the rest of this registry names them; the
    snapshot filenames above are UTC and so fall on the following day.
    Two things follow, and the second is the sharp one. First, **an id-less line here is
    not caveat 9's bench player**: those have no stat objects at all and are dropped at
    parse, whereas this is a player who pitched, and dropping her loses real outs. Second,
    **`source_updated_at` does not always move when the payload does** — Benach's id
    appears between two snapshots that both report `2026-08-10T02:28:32Z`. Caveat 25 says
    that field moving does not mean the plays changed; this says the converse fails too,
    so it cannot be used as a change detector in either direction. Diff the payload.
    The consequence for us is that the release gate reconciles **the last snapshot of each
    archived game, not every snapshot** (`ArchiveBoxscores`, issue #51). Every one of these
    24 failures is a provider correction already withdrawn, and gating releases on them
    would be gating on mistakes nobody can fix. It is the same reading as ADR-0006 and as
    caveat 24's "the last snapshot is the game", now with a measured lower bound on how
    long "last" takes to arrive: **six minutes at least, fourteen observed**.
31. **`passed_ball` is an `event_type`, and it took until the 60th archived game to appear
    once.** Found 2026-08-13 in `oxmfgfm084vlisfi` (Boston at New York), which quarantined
    on it: `"Ticara Geldenhuis advanced to third; Denver Bryant scored on a passed ball,
    unearned."` The payload is well-formed and structurally identical to `wild_pitch` — a
    pure baserunning entry whose every clause is a runner clause, the batter's plate
    appearance continuing on the next row — but the type was missing from the case group in
    `GameDerivation` that has always held `wild_pitch`, so the play fell to the default and
    was not processed at all. That single unread play produced five discrepancies (the
    unrecognized type, a `runs_scored` mismatch, Boston's team R, and one line each for the
    scorer and the pitcher) and withheld all 25 lines in the game.
    The frequency is the point worth recording: across the whole local archive `passed_ball`
    occurs 45 times and **every one of them is in this one game's snapshots**, against 18,932
    `wild_pitch` rows. A rare event type is not a malformed one, and the tail of this
    enumeration is longer than the observed distribution suggests — the local archive is
    this laptop's partial capture, so 45 is a floor. Note the count is of snapshot rows, not
    distinct plays: one play is re-served by every snapshot of its game.
32. **A game's `status` is itself revised days later, and the longest observed gap is six.**
    `8alsgvzc90ypwphl` completed `2026-08-02T12:29:47Z` reading `Final - Weather Delay`, and
    was corrected to plain `Final` at `2026-08-08T15:34:22Z` — **+6.13 days**, announced on
    the websocket as a `status_changed` frame (`global_sequence` 2536) with a
    `boxscore_updated` on its heels. Found 2026-08-14 while gathering the #52 evidence.
    This extends caveat 25 in the axis that matters for how long we listen. That one
    measured substantive post-final revision at +4h56m; the diacritic repair of caveat 7 sat
    at +5.40 days and could be dismissed as cosmetic. A *status* correction at +6.13 days is
    neither cosmetic nor quick, and it is the empirical floor under
    `Capture__ReconciliationDays` — which is twelve, and was five when this arrived, which is
    exactly why the port did not hear it (`docs/capture-side-by-side.md`). The window is not
    a round number someone liked; it is this observation with room above it.
    Two things follow. First, **`Final - Weather Delay` is not a terminal status** even
    though it starts with the word: the provider does come back and tidy it. Anything
    treating a status as settled because it contains "final" should be bounded by the
    reconciliation window rather than by the word. Second, the revision arrived only as a
    frame plus a later REST body — so a recorder not subscribed at that moment keeps the
    corrected *body* on its next poll and loses the *announcement* permanently. That is the
    asymmetry the Archive is built around, and it is worth knowing it has been exercised.
    **Where the announcement went.** For this game the port was that unsubscribed recorder —
    its reconciliation watch had let `8alsgvzc90ypwphl` go at the five-day bound (1324cf8,
    since widened to twelve in 34ede7a), so this `status_changed` frame and its trailing
    `boxscore_updated`, plus three earlier `boxscore_updated` on 08-05/06/08, exist in exactly
    one place: Homelab's frozen `./archive` working copy, and nowhere in the Archive. They are
    a **known, dated, accepted gap** — declared and reasoned in
    [ADR-0008](adr/0008-a-recorded-gap-beats-hand-writing-the-archive.md) (#123): five frames
    that carry nothing downstream needs (the corrected body is here in REST), left as a
    recorded hole rather than hand-written into the canonical bucket. Homelab's copy is the
    sole witness and is not to be deleted.
33. **`/v1/games/<id>/activity`'s `count` cannot be told from the page length, so nothing
    reads it.** The envelope is `{"activity": [...], "count": N}`, and in every response
    archived so far — 15 objects on 2026-08-10, 384 and 382 activities on the two tracked
    games, `0` on the other thirteen — `count` has equalled the length of the array beside
    it. That is exactly what both "items in this page" and "items in the game" predict,
    because `limit=1000` has never yet been made to return a short page. So the field
    carries no information we can act on: paging on it would be paging on a guess, and a
    handler that validated `count == activity.length` would reject the first genuinely
    paged response the provider ever sends. Found 2026-08-14 while wiring the ingest side of
    #85. Capture pages on the array's own length and ingest ignores the field; if a game
    ever exceeds 1000 activities, that is the moment to find out what `count` meant.
34. **A sacrifice bunt is a `groundout` carrying a `", SAC"` flag, not a `sacrifice`.**
    Found 2026-08-15 in `7sh6ncqvuaz87451` (Los Angeles at San Francisco), which
    quarantined on it: `"Joely Leguizamon grounded out to p, SAC (0-0); Skylar Kaplan
    advanced to third."` — `event_type: "groundout"`, the sacrifice expressed only as the
    `", SAC"` suffix on the batter clause, before the pitch count. Every sacrifice the
    feed had sent before — nine across the archive, all of them flies — used
    `event_type: "sacrifice"` with "sacrifice fly" spelled out in the narrative, so the
    `sacrifice` type appears to be reserved for flies and bunts ride on the out type the
    ball produced. Read as a plain groundout the play counted an at-bat the official line
    exempts (AB derived 4 vs 3, SH 0 vs 1) and withheld her line. `GameDerivation` now
    reads the flag on the whole groundout/flyout/lineout/popup/foul_out group; no `", SF"`
    analog has been observed, and a sacrifice fly mis-typed as a `flyout` would still
    quarantine because the flag alone cannot say fly.

    **The flag is not always last, and the same play proved it.** On 2026-08-21 the
    provider reworded this very clause — `source_updated_at` `2026-08-15T02:03:36Z` →
    `2026-08-21T02:10:25Z`, six days on, with the play count unchanged at 91 — from
    `grounded out to p, SAC` to `grounded out to p, SAC, bunt`. The scoring decision did
    not move: it was `SAC` on both. Only the wording did, and the `EndsWith(", SAC")` this
    caveat originally described stopped matching, charging the same at-bat and withholding
    the same line a second time (#156).

    So `SAC` is read as **one of the clause's comma-separated flags**, matched whole, and
    what trails it is the provider's business. The archive holds both wordings —
    `ppkwakaltuvio20t` sequence 50 keeps the bare form — and both snapshots of this game
    are checked-in fixtures, so neither can break without a red test.

    The general lesson outlives the fix. A clause's trailing annotation is not a suffix:
    `RBI`, `SAC`, `bunt`, `unearned` and the pitch count all ride the same comma-separated
    tail, in an order the provider revises after the fact. **Anchor on the flag, never on
    the end of the string.**

35. **An ACF image field's `value` is a WordPress attachment id, not a URL — and that
    holds for the teams' logos exactly as it does for the players' headshots.** Found
    2026-08-15 while wiring the club marks (issue #74). `team_logo.value` on the team
    records is `"6784"`, and no endpoint turns an attachment id into a URL without a
    second request per record. The only place the URL exists is `simple_value_formatted`,
    a full rendered `<img>` — read the `src` and HTML-decode it, because the query params
    arrive separated by `&amp;`:
    `https://i0.wp.com/www.womensprobaseballleague.com/wp-content/uploads/2026/07/ny-white-logo.png?fit=300%2C300&quality=80&ssl=1`.
    A `srcset` beside it lists the other renditions the CDN will serve, all of the form
    `?resize=<w>%2C<h>&quality=80&ssl=1` — which is how the site asks for a 96px mark
    rather than shipping their 300px one into a 24px slot. Three things to know about the
    assets themselves, none of them fixable from here:
    - **Two of the four are white on transparent** (`ny-white-logo.png`,
      `queens-logo-q.png`), so any light backing renders them as an empty square. A mark
      shown on this site sits on a plate that is dark in both palettes for that reason.
    - **The field is optional and the file can move.** BOS and SF are `.webp` under
      `2025/11` and `2025/12`, NY and LA `.png` under `2026/07`; the league re-uploads
      rather than replaces, so a stored URL is a snapshot of where the mark was, and
      absence is a state to render rather than an error.
    - Presto's own `static.prestosports.com` logos are **not** usable — the host answers a
      Cloudflare challenge to anything that is not a browser. The league's CDN is the only
      source, which is why these are hotlinked and no copy is held (issue #33's posture).
    - **The league publishes team colours after all** (found 2026-08-15, game-header
      churn): `wpbl_team` carries `team_color_primary` and `team_color_secondary` as
      plain hex in `value`/`simple_value_formatted` — unlike the image fields, no
      attachment-id indirection. SF `#2c1747`/`#ff2100`, NY `#091c47`/`#4aa6d9`,
      BOS `#00281e`/`#faf0df`, LA `#000000`/`#af9066`. Their own site draws each mark
      on a disc of the team's primary (the `--wpbl-game-day-*` variables in their
      game cards and team pages), which is what makes the two white-ink marks work:
      every primary is dark. This falsifies the premise recorded in
      docs/agents/styling.md and ADR-0004 that team colour would be *curated* data —
      it is league-published and sits on the record the ingest already reads for
      `team_logo`. The two zips in their media library (`League-Logos.zip`,
      `WPBL-City-Logos.zip`) also carry AI/EPS vector originals and @4x transparent
      PNGs of the league marks and per-city crest colourways; using those would mean
      self-hosting copies, which issues #33/#74 deliberately avoid — a decision to
      reopen on its own terms, not casually.
36. **A player's `position` is lower case, and a two-way player's is two positions joined
    by a slash.** Found 2026-08-15 while widening the box score (issue #137). Every
    `players[].position` in the archive is lower case — `rf`, `2b`, `ph` — and a player
    who filled more than one slot carries them as one string in the order she held them:
    `p/cf`, `lf/p`, `1b/p`. There is no separate list and no casing anywhere in the feed
    to prefer, so the string is stored exactly as sent and upper-cased where it is
    rendered (`Display.PositionLabel`). Two consequences: the field is not a code from a
    closed set and must not be parsed as one, and anything matching on it — a filter, a
    lookup of pitchers — has to allow for the slash rather than compare the whole string.

37. **The per-player `fielding` group omits zeros for four of its keys but not the other
    three, and its key set is not the one the team totals use.** Found 2026-08-16 while
    adding fielding to the player pages (issue #127). `po`, `a` and `e` are present on
    every one of the 532 carded players in the archive, zero or not — unlike `hitting`
    and `pitching`, which drop a zero like everything else in this payload (caveat 8).
    The other four (`indp`, `sba`, `csb`, `pb`) appear **only when non-zero**, so their
    absence is a zero and never a "not applicable". Two further asymmetries:

    - **`csb` is a player key and `ci` is a totals key.** This document's own list at
      § "Boxscore payload" is the *totals* set — `po a e pb sba ci indp` — and it is not
      the player set. `csb` (runners caught stealing) appears on players and was missing
      from that list; `ci` (catcher's interference) is declared on all 44 team totals in
      the archive and has never once been non-zero, or even present, on a player. Both
      are stored; only `ci` is rendered nowhere.
    - **Every carded player gets a block, a designated hitter included** — hers is
      `{"a":"0","e":"0","po":"0"}`. The entries with no block at all are the id-less
      bench names, which carry no `hitting` or `pitching` either and are dropped before
      this is read (caveat 9). So an absent block has never yet meant "she did not take
      the field"; it means the provider said nothing about a player it did not identify.

38. **Three fielding stats are charged to every player involved, so they do not sum to
    the team total.** Same pass as 37, and the one that will bite whoever writes a team
    fielding line. `po`, `a`, `e` and `pb` add up exactly — verified across all 44
    team-games in the archive, zero drift. `indp`, `sba` and `csb` do not, and they are
    not meant to:

    - `indp` is *participation* in a double play. In `qk2oug9ikob2a1hl` one double play is
      charged to all three fielders who touched the ball (2b, ss, 1b at 1 each) against a
      team total of `1`. Across the archive the players' sums exceed the totals by 55.
    - `sba` is charged to the catcher **and** the pitcher of record for the same steal, so
      it is not a statement about the catcher. The same game shows four team-total steals
      against eight on the players' lines; the archive-wide drift is +71. `csb` behaves
      identically (+5).

    A player's own season sums correctly for all seven — she is charged once per event she
    was in. It is only the sum *across a team's players within a game* that double-counts,
    which is why `SeasonAggregator` sums them per player and nothing anywhere sums them per
    team.
39. **`line[]` has an entry for the half-inning being played, not only for halves that
    were played — including the one the clock rolls into on the final out.** Found
    2026-08-18 from a reader's report of eighth innings on seven-inning games. The
    provider's runs-per-inning array is a scoreboard reading, not a record: it opens an
    inning with a `0` on *both* lines the moment the inning starts, and it never takes one
    back. Two things fall out of that, and both put a number on the page for something
    nobody batted:

    - **A home side that never came out to bat still gets a `0`.** Leading after the top
      of the 7th, it has no bottom of the 7th to play; a scoreboard writes `X` there and
      the feed writes `0`. Four of the ten finals in this copy of the Archive
      (`8m8qyyfytlcngh7s`, `qik38y6p8336rqzc`, `rr37bu1ieptkbzhp`, `v7zr9elz0xc5lqbw`).
      The same thing shows mid-game one inning lower: a snapshot taken in the top of the
      3rd already carries a third entry on the home line.
    - **Going final rolls the clock one inning past the last out.** `oxmfgfm084vlisfi`
      (2026-08-13, 6-1) is seven innings of play — last play in the bottom of the 7th,
      `ip` of `7.0` charged to both staffs — and `line[]` grows from 7 entries to 8 in the
      same snapshot that turns the status `Final`. The status agrees with the padding and
      says `Final - 8 innings`, and then cannot hold still: across the 16 final snapshots
      of that game it alternates `Final - 8 innings` → `Final` → `Final - 8 innings` →
      `Final`. On prod this hit 3 of the 15 games played. In two of them
      (`kije6tnlnl71eocg`, `ppkwakaltuvio20t`) the rolled-into half also carries a single
      play — a defensive substitution filed after the last out, typed `unknown` like every
      other roster move (caveat 1) — which is what the roll appears to be recording.

    So `line[]`'s **length cannot be trusted for a game's shape**, only its values for a
    half's runs. The play-by-play is what says an inning happened: a half-inning with a
    typed batting event in it was batted, and one holding only `unknown` entries, or
    nothing, was not. `LinescoreShape` (`WpblStats.Core.Domain`) is that reading, and it
    is display-only — reconciliation never looks at `line[]`, so no published number moves.
    It will not trim a half whose runs are non-zero even if the plays are silent about it:
    hiding a run would be a worse failure than the padding. Nothing in the Archive needs
    that guard yet — all six padded cells across the ten finals are `0` — which is the
    point of it being there.

    The status string is the same defect's other face, and the site answers it by not
    repeating the provider at all: `Display.StatusLabel` renders a finished game as `Final`
    and nothing else, whatever is hung off the end of it — including on the games that
    genuinely went to extras. A live game's `In Progress - Top of 3rd` is untouched, which
    is the whole point of saying a status.

    The suffixes are the provider's own working notes and it revises them on its own
    schedule: this one alternates snapshot to snapshot, and `- Weather Delay` took six days
    to be tidied away (caveat 32), so what a page said was partly a function of when it was
    rendered. A schedule could not adjudicate one anyway — no play-by-play loaded, and the
    rolled-clock game and the real extra-inning one arrive as identical strings. The
    boxscore *could*, having the plays right there, and deliberately does not (issue #145,
    closed by that decision): the linescore under it is already the better answer to how
    long the game went, eight columns wide and checkable against the plays.

40. **A play's `sequence` is a game-wide id, and no rendered list of plays counts the way
    it does.** Found 2026-08-18 while settling issue #153, spun out of #148 §4. In the
    payload `sequence` is dense and game-wide — `oxmfgfm084vlisfi` runs `1`…`97` in array
    order with nothing skipped — and it counts *every* entry, roster moves included
    (caveat 1). Any page that shows plays groups them by half-inning and restarts at one:
    the top of the 5th of that game is eleven plays, positions 1–11, carrying sequences
    51–61. So `sequence` 71 is not the 71st anything a reader can see, and in a
    half-inning of eleven plays it does not exist positionally at all.

    This bit for real. The quarantine reason for `ppkwakaltuvio20t` said `Play 71 (top 5)`,
    the #147 investigation read that as a position on the box-score page, landed on a
    different play, and reported the site and its own reason string as contradicting each
    other. The reason strings say **`Play seq 71 (top 5)`** now (`GameDerivation.Problem`),
    which is the same number it always was — the fix was to the wording, not the value.

    **Resolve one by sequence or by the quoted clause, never by counting.** In the site's
    own HTML each play is an `<li data-play-sequence="…">`, so the raw page answers it
    exactly; in the payload it is the `sequence` field. The reason string also quotes the
    play description it read (#148 §3), which is a content match anyone can make without
    either.
41. **The feed can open a play row and leave it empty.** Found 2026-08-20 in
    `dtksss0az7dpa97f` (NY @ BOS). From `sequence` 77 the provider began
    publishing rows with an **empty `narrative`, an empty `batter_name`, `event_type:
    "unknown"`, and `outs` and `runs_scored` both `0`** — the row exists, carries its
    inning, half and `pitcher_name`, and says nothing else. Fourteen by the final, and the
    snapshots show them arriving one at a time as the innings were played rather than
    appearing at the end: `01:29Z` had one, `01:53Z` had thirteen, and the game went
    `Final` at `02:03Z` with the set unchanged. Still unfilled against the live endpoint
    at `02:40Z`.

    **Whether it stays that way is not yet known, and the wording here is deliberate about
    that.** Thirty-five minutes past a final is nothing: caveat 30 has a boxscore settling
    in stages over the minutes after a game, and caveat 32's `- Weather Delay` took six
    days to be tidied away. Capture snapshots a finished game hourly for
    `Capture__ReconciliationDays` — 12, so until 2026-09-01 — and a backfill inside that
    window reaches the Archive, re-derives, and clears the quarantine with nothing to do by
    hand. `reconciliation-check.sh` is what reports it if the window shuts on the game
    still empty, which is the point at which it *is* permanent and a parser change against
    the snapshots already held is the only remaining move. Nothing below assumes that
    outcome.

    Thirteen of the fourteen are the whole of New York's 6th and 7th at bat, so what is
    missing is not a detail but two innings of offence: a run, three hits, ten plate
    appearances, and the entirety of Denver Bryant's 2.1 innings of relief, whose derived
    line is absent altogether against a boxscore line of 7 outs and 13 batters faced.
    **Nothing recovers it.** The archived websocket frames carry the same empty rows in
    both `old_value` and `new_value`, and the game has no tracking activity (`/activity`
    returns `count: 0`), so there is no second source to read it out of.

    **This is not caveat 1's blank narrative.** Three archived games — `8alsgvzc90ypwphl`,
    `qik38y6p8336rqzc`, `v7zr9elz0xc5lqbw` — carry a single row with an empty `narrative`
    that still names the batter at the plate, and all three reconcile exactly: they are
    baserunning annotations and the substitution row of #89, rows whose text failed. A row
    with **neither a narrative nor a batter** is a different animal — a placeholder that
    was never written — and that pair is the discriminator `GameDerivation` tests. It
    reports one as a game-scoped problem and leaves the other silently skipped, because
    quarantining those three would withhold correct lines to announce a gap that costs
    nothing.

    Two things follow for anyone reading a quarantine. The cause a reader is shown says the
    gap is in the feed (`QuarantineCauses`), ahead of the team-totals shape these leave
    behind — which would otherwise tell them this site misread a play it cannot name, and
    send them looking for a parser defect that is not there. And since ADR-0011 the
    `EveryArchivedFinalGame_HasNoDisagreementThisSiteIsResponsibleFor` gate no longer asks
    this game to reconcile at all: it blocks a release only on the shapes attributed to
    this site's own reading, and a game whose disagreement is the feed's passes.

    What the empty rows are still needed for is the *evidence*. A game excused as the
    league's defect must have that defect visible in the payload — the gate counts the
    empty rows itself and requires the derivation to have reported exactly that many, in
    both directions. So the count is **read off the payload rather than kept as a list of
    game ids**, and that is the whole of how it copes with not knowing: the moment the
    provider fills the rows in, the newest snapshot counts zero and the assertion follows
    it — no entry to prune, and no stale one left behind to let this site blame the
    provider for a defect of its own.

42. **A post-final revision that inserts a play renumbers every `sequence` after it.**
    Found 2026-08-21 while re-checking whether caveat 41's empty rows had been filled in.
    They had not — but the game had been revised eleven hours past its final, growing from
    96 plays to 98 (a wild pitch and a walk inserted in the bottom of the 2nd, plus two
    rows reworded), and the fourteen empty rows moved `67, 77…93` → `69, 79…95`. Every one
    of them shifted by exactly the two inserted ahead of them.

    Not a one-off. Four of the six archived games with a post-final revision renumber:
    `dtksss0az7dpa97f` by 2, `ppkwakaltuvio20t` and `8alsgvzc90ypwphl` by 1 for the 26 and
    6 plays respectively that fall after the insertion point, and `v4tqgh11vbo55wl3` by 1
    from seq 45 on (caveat 50, found 2026-09-05 — nine days past that game's final, and the
    revision that put it in quarantine). (`kije6tnlnl71eocg`'s extra play was appended past
    the last out, so nothing moved; `qik38y6p8336rqzc`'s revision landed six minutes after
    the final rather than days.)

    So **`sequence` is stable within a snapshot and not across them**, which is the sharp
    edge on caveat 40. Resolving a play by `sequence` is still right for a reason string
    read against the snapshot it was derived from — the site re-derives a quarantined game
    on every process start, so what `/quarantine` shows is always keyed to the newest
    payload. What is not safe is a `Play seq N` **quoted somewhere durable** — a filed
    issue, a healthchecks.io ping body, a comment in this file — and read back later
    against a payload that has since been revised. The play description the reason string
    also quotes (#148 §3) is the reference that survives a renumbering; the number is not.

    `ppkwakaltuvio20t`, whose `Play seq 71` is caveat 40's own worked example, is one of
    the three that renumbered — and seq 71 there happens to have survived, reworded rather
    than moved, because its game's insertion fell later. That is luck, not a property.

43. **The two interference calls are typed differently from each other, and neither is
    typed usefully.** Found 2026-08-31 while working the quarantine list. Batter's
    interference arrives as `event_type: "out"` — `Adelaide Frank out on batter's
    interference (1-2 FKB).` (`n89hf3ji823n4p07`, seq 60) — and catcher's interference as
    `event_type: "unknown"`, in among the substitutions — `Jua Park reached on catcher's
    interference (2-0 BB); …` (`aqe6d881m2xt0khm`, seq 53).

    The typing is the trap in both directions. `out` reads like a batter retired on the
    bases, but the clause names no base, because nobody threw anywhere — so a discriminator
    built on `out at <base>` does not fire and the whole clause goes unread. `unknown` is
    the type the feed already uses for roster moves and baserunning annotations, none of
    which carry a stat, so a catch-all there swallows the one entry in it that does.

    They also score as opposites, which is why they want a branch each rather than one
    pattern spelling `interference`: batter's interference retires the batter and **is
    charged as an at-bat**; catcher's interference awards her first and is **neither an
    at-bat nor a walk**, moving no batting counter but the plate appearance. Both are a
    batter faced for the pitcher, and the batter awarded first is a runner the pitcher is
    on the hook for — miss that and the run she scores has no responsible pitcher.

44. **A dropped third strike can carry three events in the batter's own clause.**
    `Suzuka Yamamoto struck out swinging, reached first on an error by c, out at second p
    to ss (2-2 BFBFFS); …` (`aqe6d881m2xt0khm`, seq 95): struck out, reached, and was then
    thrown out — all before the first `;`, where a runner's out would normally arrive as a
    trailing clause of its own. A reader that stops at `reached` puts her on and never
    counts the out, which leaves the pitcher an out short and every play after it in the
    half-inning disagreeing with the `outs` field. Same shape as a hit stretched into an
    out (caveat 15), and it takes the same guard.

45. **So can a fielder's choice — and that closes the family.** `Alyssa Zettlemoyer
    reached on a fielder's choice, out at second 2b to ss (0-0); Kylee Lahners advanced to
    second.` (`zpp9h33tj77csmoq`, seq 26): the batter reached and was retired inside her
    own clause, while the runner the fielder's choice would normally retire advances in a
    trailing clause of her own and scores on the next play. The feed's own `outs` field
    agrees the out is the batter's — 1 before this play, 2 before the next. Counting no out
    ran the half-inning an out short from there on and left Ayami Sato a third of an inning
    short of the box score.

    That is the fourth event type to wear caveat 15's shape, after `single`, `double` and
    the dropped third strike of caveat 44, and scanning the newest snapshot of every
    archived game for `, out at <base>` in a batter clause says those four are the whole
    population (2026-08-31: 10 strikeouts, 6 singles, 1 double, 1 fielder's choice). So the
    guard now lives once in `GameDerivation.ReachedOrRetired` rather than in a copy per
    branch — a fifth event type that puts a batter on needs to route through it, not to
    grow its own.

46. **A clause can arrive with its verb gone and the name printed twice.** `Caitlin Eynon
    doubled down the lf line, 2 RBI (0-2 KFF); Sarah Edwards advanced to third; Jamie
    Mackay scored; Samaria Benitez Samaria Benitez.` (`mksw641s8uwrx6vp`, seq 10). The last
    clause is not a grammar this parser has not learned — it is not a clause at all, and no
    form in caveat 15's grammar could ever take that shape. Everything in the game
    reconciles if it is `Samaria Benitez scored`, and the play's own `2 RBI` against a
    single `scored` clause says the same, but reading a run out of an RBI count is
    correcting the feed rather than explaining it (ADR-0005). So the run is not derived, the
    four figures it leaves short stay withheld — Benitez's R, Emi Saiki's R and ER, and the
    Queens' team R — and what the reader is given instead is the clause quoted and named as
    the provider's.

    Detected as one phrase printed twice and nothing wider, deliberately: every
    unreadable clause before this one turned out to be a form worth learning, so the only
    shape allowed to be blamed on the provider is one the grammar cannot produce. The
    reconciliation gate counts these clauses off the payload the way it counts caveat 41's
    empty rows, and requires the derivation to have reported exactly that many: since
    ADR-0011 the game is not asked to reconcile, but blaming the league for it is only
    allowed while the league's own bytes still show the defect. The count goes to zero by
    itself if the provider ever republishes the play.

47. **After a substitution the feed can go on naming the player who left.** Both the play's
    `batter_name` and its narrative keep the departed player's name, while the league's own
    box score credits the one who came in. Two games:

    - `swof9w8fb4z5n6yz` seq 106, `Ela Day-Bédard struck out swinging (2-2 FBKBFS)`, after
      `Liz Gilder to p for Ela Day-Bédard.` at seq 78. The box splits them by the kind of
      strikeout — Ela's one is `kl` (seq 49, looking), Gilder's is `so` with no `kl`, and
      seq 106 is swinging.
    - `zpp9h33tj77csmoq` seq 99, `Amira Hondras singled to left field (3-2 BKBKB)`, after
      `Mo'ne Davis to cf for Amira Hondras.` at seq 52. Davis entered in the 4th, so the
      other single under Hondras's name (seq 16, top 2) cannot be hers.

    The batting order does not settle it on its own. In `zpp9h33tj77csmoq` the order says
    spot 5 was due at seq 74 *and* seq 99, and the box score gives seq 74's called strikeout
    to Hondras — so a reader following the order alone moves a strikeout that is correctly
    attributed today. Neither does the substitution timeline: fourteen roster-move rows
    touch four players in that game, two of them the malformed `/  for <Name>.` form with
    the subject dropped (caveat 1), so lineup occupancy is never provably complete.

    What settles it is the official line, and that is what this site now follows where a
    team's disagreement is exactly a swap between two players a substitution row of the same
    game names together — see ADR-0010 for the conditions and their cost, and
    `SubstitutedBatters` for the rule. The play is unchanged and no figure is invented; the
    box score supplies the name. Every game it fires on discloses it on its own page.
48. **`/v1/games` is paginated, and its default page is 50 entries.** `GET /v1/games` with
    nothing else on it serves the first 50 schedule entries and says nothing whatsoever
    about the rest — no `next`, no total, and a `count` that is *the page's* count and not
    the season's. Both `limit` and `offset` work: measured 2026-09-03, `GET /v1/games`
    returned `count: 50` ending at 2026-08-30, `?limit=1000` returned `count: 58` ending at
    2026-09-06, and `?offset=50` returned `count: 8` — the same eight entries, so the two
    parameters agree with each other and neither field is a total. `?limit=5` is honoured
    too, so the 50 is a default rather than a cap.

    This bit, hard. Capture called the endpoint unpaged from the day it was written, which
    was correct while the season was 37 entries and silently wrong from 2026-08-30, when the
    provider minted the 51st. For the four days to 2026-09-03 the tail of the schedule
    reached nothing: two games that had been played and gone final were not in the Archive,
    not in Postgres and not on the site, the league's own standings said 26 games played
    against the 24 the site could show, and `gstfxmwv1zkcza31` — the game actually played on
    Aug 30 — 404ed while the abandoned placeholder it replaced (`pvp728vuqo0l7sh2`, caveat
    2) went on rendering an empty box score, because the entry that would have superseded it
    was the 51st.

    Capture now walks the schedule with `limit`/`offset` the way it walks a game's tracking
    list, and — this is the part that matters — it ends the walk on a page **shorter than
    the provider's own 50**, not on one shorter than it asked for. A page of exactly what
    was asked for is the only signal the provider gives that there may be more, and it gives
    nothing at all when it decides the page size itself: an implementation that asked for
    1000 and stopped at the first page under 1000 would work today and break the day the
    endpoint caps `limit` again, in exactly this way, unobserved. A full page that holds
    nothing new, and the paging bound, are both logged as warnings — the two remaining ways
    the walk can end early.
49. **A clause no batter branch claims can be eaten by the runner grammar and reported
    nowhere.** `Ashton Lansdell reached first on a dropped fly by cf, advanced to second on
    the error (0-1 K).` (`awbrugq1q63c3uph`, seq 8, typed `unknown`). The phrasing is the
    small half of this. A fielding misplay put the batter on and the feed spelled it without
    the word `error`, so the pattern that reads a batter onto the bases — written as
    "reached … on a … error", because that is how every earlier one read — did not
    recognize it. The newest snapshot of every archived game holds 53 batter-reaching
    clauses typed `unknown`: 52 say `error` outright and this is the other one (2026-09-05).

    The large half is what the parser did next, and it is the part worth reading. With no
    batter branch claiming the play, every clause of it went to the runner grammar, where
    `advanced to second` matched — and the lazy name group in front of that phrase, which is
    forbidden to span an action phrase (caveat 15) and forbidden nothing else, took `Ashton
    Lansdell reached first on a dropped fly by cf,` for a runner's name. An advancement
    carrying no trailing event records nothing, which is the correct reading of `Amanda
    Gianelloni advanced to second on a wild pitch`, so the parser recorded nothing — and
    **said nothing**. No plate appearance, no at-bat, no batter faced, and no problem
    reported. The two short figures reached `/quarantine` under "the cause has not been
    established", which was true of the site and false of the evidence: the cause was one
    clause of one play in the same game.

    That is the failure mode this registry is for. An unreadable clause is normally loud —
    every other arm of the runner grammar records something, so a clause none of them
    recognizes falls to the end and is named with its text quoted. The advancement arm is
    the one that can match and legitimately record nothing, which makes it the one way out
    of the grammar with no report at the end of it.

    Both halves are closed, and the second one is the fix. The reaching pattern now reads
    *which base she reached* rather than *what the misplay is called*: `reached
    first|second|third|home on …` is the batter's clause and puts her on, whatever the feed
    calls what the fielder did, while the two things a batter reaches on that are **not** a
    misplay — a fielder's choice and catcher's interference — both say `reached on …` with
    no base in front of it and are claimed elsewhere on the event type. And the advancement
    arm now requires the name it matched to be somebody in this game, reporting it as this
    site's own misreading when it is not, with the narrative quoted (#147, #148 §3). Nothing
    in the Archive trips that check — every snapshot of every game, 2026-09-05 — so what it
    costs is nothing and what it buys is that the next phrasing the grammar has not learned
    is attributed rather than swallowed.

    One sibling clause is deliberately untouched: `Denae Benites struck out swinging,
    reached first on a wild pitch (2-2 BBFSS).` (`gstfxmwv1zkcza31`, seq 2) is the
    dropped-third-strike path of caveat 44, typed `strikeout`, and the switch claims it on
    the event type long before any of this is consulted. Widening the reaching pattern must
    never reach it: read as an ordinary reaching it would still charge the at-bat, and would
    quietly drop the strikeout off both her line and the pitcher's.

50. **Two more batter events arrive under `event_type: "unknown"`, and a post-final
    revision can introduce them into a game that reconciled.** Found 2026-09-05 in
    `v4tqgh11vbo55wl3` (2026-08-26 BOS @ LA), which had been clean since its final nine
    days earlier. The provider republished the whole play-by-play — a stolen base became a
    passed ball, two RBI became one plus a throwing error, a dozen clauses were reworded —
    and inside that revision the bottom of the 3rd gained both of these:

    - `Diana Ibarra infield fly to ss (3-1 BKBB).` (seq 43), which the earlier snapshots
      spelled `Diana Ibarra popped up to ss` and typed `popup`. It is a real out and a real
      at-bat — the infield fly rule retires the batter when the umpire calls it, caught or
      not — and the feed's own `outs` field agrees: 1 at this play, 2 at the next. Under
      `unknown` it read as a baserunning annotation and counted nothing, which took the
      at-bat, the pitcher's out and her batter faced, and then reported three plays after it
      as `outs field says 2 but 1 were derived`. Eight disagreements from one unread clause;
      seven of them numbers nothing was wrong with.
    - `Ashton Lansdell Dropped foul ball, E3 (0-0).` (seq 45), a row that had never existed
      before the revision. It carries no stat at all: it retires nobody, the `E3` is the
      first baseman's error and errors are the box score's to report, and — unlike anything
      else the parser reads — **it does not end the plate appearance**. Lansdell strikes out
      at seq 46, in the at-bat this row is the middle of. So the correct handling is
      silence, alongside `Failed pickoff attempt` and the roster moves; counting a plate
      appearance would charge her twice for one trip.

    The capital D mid-clause is the feed's own, exactly as in `Failed pickoff attempt`.
    Both patterns are deliberately narrow — one archived occurrence each, and a shape seen
    once says nothing about the shapes around it (the argument caveat 46 settles for the
    doubled phrase). A clause that spells either of these some third way should stay
    unrecognized and be looked at, not be swallowed by a pattern written wide today.

    Two things this costs beyond the parse. The revision inserted a play, so every
    `sequence` from 45 on shifted by one — caveat 42's tally of three renumberings in five
    revised games is one short as of this game, and its warning about a `Play seq N` quoted
    somewhere durable is what it looks like in practice. And a game reconciling is not a
    property it keeps: this one passed the release gate for nine days and then stopped,
    without a line of code changing, because the league rewrote what it said.

51. **The `SAC` flag can ride a clause that puts the batter on, not one that retires her.**
    Caveat 34's second shape, found 2026-09-05 in `oozmyb0viot6et3k` (San Francisco at New
    York, 2026-09-04), which quarantined on it. Sequence 36: `"Suzu Narasaki reached first
    on an error by 3b, SAC (1-0 B); Madison Willan advanced to second."` — `event_type:
    "unknown"`, the reach-on-error shape, with the flag in its usual place at the end of the
    batter clause. She laid the bunt down, the third baseman threw it away, and official
    scoring credits the sacrifice and charges no at-bat all the same (her line: `ab: 1`,
    `sh: 1`): the sacrifice is earned by giving herself up, not by being retired, and the
    fielder's mistake does not take it back. Read as a plain reach-on-error the play charged
    the at-bat her line exempts and left the sacrifice hit uncounted — AB derived 2 vs 1, SH
    0 vs 1 — so her batting published the league's figures instead of this site's.

    It is rare and it is the whole population: surveyed over every archived boxscore, `SAC`
    appears in four clause shapes and no others — `grounded out to p, SAC` (243 snapshots),
    `grounded out to c, SAC` (50), this clause (4 snapshots, all of them the one play in the
    one game), and `grounded out to p, SAC, bunt` (2, the rewording of caveat 34's second
    half). `GameDerivation` now reads the flag on the reached-on-error branch with the same
    `IsSacrificeFlagged` helper as the groundout group: the at-bat is exempted, a sacrifice
    hit is credited, and the batter is still put on base, because she is on.

    The credit is a sacrifice **hit** unconditionally, and that is a fact about the feed
    rather than about the rules — a fly dropped for an error can be scored a sacrifice fly,
    so the rules do allow a sacrifice on a clause like this one. The feed does not spell it
    that way: no `SAC` flag has ever appeared on a fly, and every sacrifice fly it has sent
    arrives as `event_type: "sacrifice"` with "sacrifice fly" in the narrative, which is a
    branch of its own. So a flagged reach means a bunt. The day that stops being true the
    game disagrees by SF and SH in opposite directions, which names the play rather than
    quietly moving a number.

52. **`presto_data.eventTypeCode` and `presto_data.eventTypeDescription` are the feed's
    third and fourth words for the phase of a game, and all four say "regular".**
    Registered 2026-09-05 by ADR-0012, which needed to know everything the feed could say
    about the postseason. A schedule entry states it four times over: the top-level
    `game_type` (`"regular"`), `presto_data.eventType.isPostSeason` (`false`), and these
    two — `eventTypeCode: "regular"` with `eventTypeDescription: "Regular Season"`, the
    code and the label Presto renders from it. Every one of the four is constant across all
    fifty-nine games in the live feed and all fifteen games-index fixtures in the repo, the
    eleven postseason fixtures included. (True until the postseason began: the games the
    feed filed under its playoffs season say so in all four — caveat 55.)

    **`eventTypeCode` is listed in caveat 5 as "redundant with fields already stored", and
    that has stopped being true.** It was written when nothing on the site read a phase, so
    a second spelling of `game_type` was worth nothing; since ADR-0012 a phase is a column,
    the site's classification takes `game_type` and `isPostSeason` as its first two signals,
    and a third independent statement of the same claim is a thing that can disagree with
    them. It is also the likeliest of the four to move first, being the code the description
    is rendered from rather than a field the proxy composes.

    Neither is ingested. They carry nothing `game_type` does not while all four agree, and
    a column for a constant is a column that hides the day it stops being one — the Archive
    holds every byte of them regardless, and this entry is what makes them findable when
    somebody has reason to look. The related open question below, whether `game_type` values
    other than `regular` ever appear, is the same question asked of all four.
53. **The provider mints a new player id when a player changes team, and again for the
    postseason — and the league's directory names only one of them.** Found by the
    2026-11-15 name audit (issue #226). From the first postseason game (Series A, from
    2026-09-09) every club plays under a new team id — `07xl5m9s98ckxth4` New York,
    `e1u35z4hgkmddl84` Los Angeles, `rknw1oz8pl20apx4` Boston, `r622khgeymi55fwo`
    San Francisco — and every player on it under a new player id. A mid-season move does
    the same: Diana Ibarra is `moizfkn9dtrm4vno` for New York, `27svefz41ds4k58k` for
    Los Angeles from 2026-08-22, and `codwzeph1tx75yns` for Los Angeles in the postseason;
    Suzu Narasaki the same in the other direction. No two ids of one woman ever share a
    game. The `wpbl_player` directory's `stats_player_id` names one id per woman, so 66 of
    the 131 ids with games had no record: they rendered the feed's spelling (seven of them
    wrongly — "Emi Saki", "Isabella Villareal", "Suzu Naraski", and the accents of
    Andréanne Leblanc, Ela Day-Bédard, Maïka Dumais and Samaria Benítez) and none of the
    portrait, bio or profile link. Four signed women — Olivia Bricker, Addisyn Baird,
    Paloma Benach, Peyton Coria — have no `stats_player_id` at all, and so none of their
    ids had a record. The feed is not self-consistent about these ids either: the same
    postseason id is "Emi Saki" in some snapshots and "Emi Saiki" in others, and
    `kfli26dz84mtz2rh` is mostly "Catherine O'Sullivan" for a woman the league and the
    feed's own regular-season id call Claire.

    **Handled by a hand-curated alias table**, `src/WpblStats.Core/Curation/player-id-aliases.json`:
    each extra id names the directory record of the woman it belongs to — by the record's
    `stats_player_id`, or by its slug for the four with none — and
    `PlayerDirectoryIngestor` applies the record to every id of hers. A record that names
    an id itself wins over an alias for it — but the ingestor enforces that only within
    one directory page (the directory is captured as `-p01` and `-p02`). Across pages it
    does not: an alias on one page can still overwrite a record on the other that has
    since come to name the same id, and what catches that is the audit, which reports
    such an alias as redundant for a person to remove. Nothing matches on names at runtime;
    `scripts/player-id-audit.sh` lists every id with games that neither a record nor an
    alias reaches, with the feed's names and the closest directory candidates, and exits
    nonzero while there is one — run it after a new season, a trade, or a new postseason,
    and add what it finds by hand. Each woman's ids stay separate players, and every
    per-game line stays under the id the feed recorded it with; since issue #227 one of
    them is her canonical page (`Player.CanonicalProviderId`, assigned by
    `CanonicalPlayers`, which groups on this table through
    `PlayerIdAliases.DirectoryKeyFor`), and her season lines sum all her ids' games per
    phase under it.
54. **Since 2026-11-12 the league's WordPress serves ACF fields unformatted.** Every
    capture of all four collections up to `20261111T030923.353660Z` carries each ACF field
    as `{value, value_formatted, simple_value_formatted, field}`; every one from
    `20261112T030931.534698Z` on carries the bare value — `"first_name": "Paloma"`,
    `"stats_player_id": ""`, and `"headshot": 8032`, the attachment id with no URL
    anywhere in the record (caveat 35's `<img>` is gone). Nothing errors: `Acf.Field` reads
    `value` off an object, finds a string, and returns empty for every field of every
    record. For the player directory that meant every record read as having no stats id,
    so ingest updated nobody and the database kept the last formatted snapshot's
    biographies; with records kept by slug for the alias table (caveat 53), it would
    instead have applied blanks over them. `Acf.IsFormatted` now makes the directory count
    such a record as unreadable — the ingest log's `unreadable` figure is the signal — so
    the last formatted capture stays what the site shows, portraits included.
    **The other three collections are not guarded** (issue #228). `wpbl_team` and `wpbl_game` key on
    an ACF id (`stats_team_id`, `stats_game_id`) that now reads empty, so they match
    nothing; `wpbl_venue` keys on the post id and so still upserts, writing empty
    address, city, state, capacity and map link over what was there. Recovering the
    portraits needs either `?acf_format=standard` on the capture's request, if the site
    honours it, or a second request per headshot to `/wp-json/wp/v2/media/<id>`.
55. **The provider files the postseason under a season of its own, and gives every club a
    new team id for it.** Registered 2026-11-15 by issue #227, which put a woman's
    postseason and regular-season games on one page and so was the first code to meet
    both halves of her year at once. The ten postseason games (Series A from 2026-09-09
    to the Championship's end on 09-22) carry `season_id` `i6lv598xq7fqc0z7`, "Womens Pro
    Baseball League Playoffs 2026" (`startDate` 2026-03-01, `endDate` 2027-11-15), not the
    regular season's `c9sgab9f9yx00z75`; and every club plays them under a new team id —
    Boston is `9f08or2mffx81409` all summer and `rknw1oz8pl20apx4` in September, and
    caveat 53 lists the other three (it also mints every player on them a new player id,
    which is that caveat's subject). Across every games capture in the Archive no game has
    ever moved between the two seasons. Those ten entries are also where caveat 52 stopped
    being true: each says `game_type: "postSeason"`, `eventType.isPostSeason: true`,
    `eventTypeCode: "postSeason"` and `eventTypeDescription: "Post-Season/Play-Offs"`, so
    the flags have classified every postseason game the
    feed has served and the date backstop has never had to.

    What it costs: one year of the league is two seasons and, for each club, two `Team`
    rows — which the site would hold even without the new team ids, since teams are
    stored per season. But each club's `wpbl_team` record names only the regular
    season's id, so without the alias table below the postseason rows carry none of the
    league's data — no crest on a postseason box score — and a club's team page would be
    one half of its year. Two of one woman's ids never meet on one `Team` row: a traded
    woman's are on different clubs, and her postseason id is on a different `Team` row
    from her regular-season one (checked over all 71 archived box scores, 2026-11-15: none
    of the 60 women with several ids has two on one team id). The player page cannot take
    "her latest season" as the highest season id she holds a line in, which would show her
    playoffs and drop her summer; it picks a season **per phase** — the latest she holds a
    line in for that phase, never one older than her latest regular season — and
    `LeagueFigures.BehindPlayerAsync` names a section by its season as well as its phase.
    The team page picks its club's year the same way, from the games of every row under
    either id (`PageYear`, shared by both pages and by the team page's freshness, issue
    #238). **That pick assumes a playoffs season is created after its regular season:**
    `Season.Id` is minted in the order games-index entries are first ingested, which holds
    while a postseason's games first appear in the feed after its regular season's have. A
    database rebuilt from one capture that lists a playoffs game ahead of every
    regular-season one would give the playoffs the lower id, and the page would show that
    year's regular season and no postseason.

    **The team ids are handled by a hand-curated alias table** (issue #236),
    `src/WpblStats.Core/Curation/team-id-aliases.json`: each postseason team id names the
    `stats_team_id` of its club, read by `TeamIdAliases`. A club's canonical team id is the
    one its league record names, so it needs no rule the way a woman's does: the games-index
    upsert stores it on every row as `Team.CanonicalProviderId` (an id the table does not
    mention is its own), and `LeagueTeamIngestor` joins each record on that rather than on
    `ProviderId`, so the record's post id, abbreviation, colours, logo and profile reach
    the club's postseason rows too. Every team link the site renders goes to the club's
    canonical page, the postseason id's URL answers 301 there, and only the canonical page
    is in the sitemap, dated by the newest game either id played (issue #237). That page
    is the club's whole year: schedule, roster and stats over both ids' rows, still one
    section per phase, and a woman's per-club rows on her own page group by canonical team
    id rather than by row (issue #238). `scripts/player-id-audit.sh` audits the team ids
    beside the player ids — every team id a box score or the games index carries that no
    record names and no alias reaches, and an alias that is redundant, stale, doubled or
    chained — under the same exit code. Run it when a new season or postseason starts: the
    provider will presumably mint new ids again.

    **And the playoffs season has a standings table of its own.** ADR-0012 found
    `scope=postseason` refused and concluded there is no postseason table, but
    `/v1/seasons/i6lv598xq7fqc0z7/standings` answers at the default overall scope like any
    season: the Archive holds 247 snapshots under `rest/standings/i6lv598xq7fqc0z7/`, empty
    (`count: 0`) at the first capture on 2026-09-09 and listing teams from 09-10 on, the
    last reaching `source_through` 2026-09-23T02:48:20Z — the four clubs under their team
    id aliases with their postseason win–loss, a postseason table in all but name. Ingest stores it
    like any season's table, so until issue #239 the home page, which showed the season
    with the newest id holding standings rows, showed the playoffs' table all autumn under
    a heading that could never say "final" (the playoffs season has no regular-season
    end). It now shows the table of the latest season that holds a regular-season game
    and has a table, so a new season's opening days keep last year's final table rather
    than a blank (#249); the playoffs' table is still ingested and is shown nowhere
    (bracket revisit parked as #252).

## Player bios and portraits: a second source, the league's WordPress site

Recon 2026-08-05. The stats proxy has no player endpoint and boxscores carry only
`uniform`, `bats`, `throws` — everything biographical lives on the league's marketing
site, `www.womensprobaseballleague.com`, which is WordPress with an open REST API.

```
GET /wp-json/wp/v2/wpbl_player?per_page=100&page=1   # 130 players over two pages
```

`X-WP-Total: 130`, `X-WP-TotalPages: 2` — the header pagination is read rather than
guessed. No auth. ACF fields arrive inline on each record, each as
`{value, value_formatted, simple_value_formatted}` — **`value` is the clean scalar and is
what to read.** `simple_value_formatted` is **rendered HTML** for several fields (`bats`
and `throws` come wrapped in `<span class="value-item">`, `team_post` as an `<a>`), so it
is worth reading for exactly one field: `headshot`, where it is a full `<img>` tag holding
the only copy of the portrait URL — the field's own `value` is the bare attachment id, and
no endpoint turns that into a URL without a second request per player. The same is true of
`team_logo` on the team records, and for the same reason (caveat 35): one reader,
`Acf.ImageUrl`, serves both. Fields present: `headshot`, `bio`, `first_name`, `last_name`,
`jersey_number`, `primary_position`, `bats`, `throws`, `birthdate`, `country`,
`state`, `city`, `team_post`, `player_status`, `draft_selection_rank`, `sort_order`,
`instagram_account`, `twitter_account`, `tiktok_account`, `youtube_account`,
`player_news_tag`, and `stats_player_id`. A `player_position` taxonomy is attached
separately as term ids.

**`stats_player_id` is the Presto player id.** This is the find: an exact join key to
`boxscore.teams[].players[].id`, published by the league itself. Verified against
`8alsgvzc90ypwphl` — 29 of 29 boxscore player ids matched a WordPress record. No name
matching, and therefore none of the fragility that joining on names carries (caveat 7).

Coverage, of all 130 records / of the 60 with `player_status: signed`:

| Field | All 130 | Signed 60 |
| --- | --- | --- |
| `stats_player_id` | 66 | **60** |
| `headshot` | 128 | **60** |
| `birthdate` | 128 | 60 |
| `bats` / `throws` | 129 | 60 |
| `city` / `country` | 125 / 130 | 60 |
| `bio` (prose paragraph) | 70 | **30** |
| `instagram_account` | 93 | 42 |
| `height`, `weight_lb`, `school`, `scouting_report` | **0** | **0** |

The 70 records without a `stats_player_id` are drafted-but-unsigned, undrafted, and
`drafted_not_signed` players — outside our universe. (Not all of them, it turned out: four
signed women's records never got one, and an id names only one of a woman's ids anyway —
caveat 53. The alias table reaches those records by slug.) Every rostered player has both an
id and a portrait; **bios are the only real gap, and it is upstream** — half the signed
roster has no bio written, which no amount of care on our side fixes. `height`,
`weight_lb`, `school` and `scouting_report` are declared ACF fields that are empty for
every single player, so treat them as nonexistent rather than as data to wait for.
(`docs/PLAN.md` recorded the league's player explorer as carrying height and hometown;
hometown yes, height no longer.)

The post type is `wpbl_player` — note that `wp/v2/players` and `wp/v2/player` both 404,
and the public URLs are `/players/<slug>/` while `guid` still points at the
`/draft-picks/<slug>/` path the records were created under in November 2025.

**Portrait URLs** are Jetpack CDN links (`i0.wp.com/…/wp-content/uploads/2026/08/<team>-<slug>.webp`)
with `resize=` variants from 50px to 360px in the `srcset`. Photos are the league's
copyright; hotlinking leaves the copy on their infrastructure, mirroring to Spaces makes
one of our own. **Decided (#33): hotlink.** The page points `<img src>` at their CDN, we
hold no copy of any photograph, and each player page credits and links her profile on
their site. If they add a referer rule the portraits go and the pages still work — which
is the cheapest possible way to learn their position, and leaves a data partnership
(§ "The Presto origin is not directly reachable") worth more than any of this intact.

Captured daily under its own Archive prefix, `wp/players/<stamp>-p<NN>.json`, one object
per page under one capture stamp — a different provider from the stats feed, so a
different prefix and a different cadence. It is the one capture loop that contains its own
failures instead of taking the host down: a missed frame is gone forever, a missed player
directory is refetchable tomorrow, and killing the process would drop live game sockets to
report that a marketing site was down.

**Robots and terms.** `robots.txt` is `Allow: /` for generic agents with
`Content-Signal: search=yes, ai-train=no, use=reference` — "reference" is precisely our
use, and we are not training on it. But `ClaudeBot`, `GPTBot`, `CCBot`, `Amazonbot`,
`Google-Extended`, `Bytespider`, `meta-externalagent` and
`CloudflareBrowserRenderingCrawler` are each `Disallow: /`. Our fetcher is none of
those; send an honest descriptive user-agent that identifies the project and does not
impersonate a browser or read as an AI crawler. There is no published terms-of-use page
(`/terms-of-use/` 404s). This is roster metadata, not live data: fetch it daily at most,
not per-game.

## The league's game records: an authority on when a game starts

Recon 2026-08-07, prompted by issue #73. The same WordPress API that serves `wpbl_player`
also serves **`wpbl_game`** (31 published records; `wpbl_venue`, `wpbl_team`,
`wpbl_transaction` and `wpbl_video` are there too). Same shape as the player records —
ACF fields inline, each `{value, value_formatted, simple_value_formatted}`, `value` being
the clean scalar.

```
GET /wp-json/wp/v2/wpbl_game?per_page=100
```

**31 records against the feed's 33 entries, and the difference is the two entries the
provider had abandoned by then.** Take out `mcns90grkf4vinwa` and `gnja1cz7onrn3lmt`
(caveat 2) and the feed describes 31 games — exactly what the league publishes. That was
independent corroboration that those two entries are not games, from a source with no
reason to agree with our reading of the first one, and it is now the weaker half of the
argument: the league names the entry that was played outright, in `stats_game_id`. The
counts have moved on since — the feed carried 37 entries by 2026-08-09, one abandoned per
game day.

One of the 31 is a placeholder: the `20260909` record carries a date and nothing else — no
time, no teams, no venue. It parses like any other record and joins to nothing, which is
correct; the league has not scheduled that game yet.

What matters here is the start: `game_date` (`"20260820"`), `game_time` (`"18:30:00"`)
and `game_timezone` (`"America/Chicago"` on every record) — the league stating a local
kickoff in the venue's own zone, which is exactly what Presto mangles (caveat 22). Across
the 33 schedule entries the feed carries, these settle **33 of 33** in favour of the
corrected start and 4 of 33 in favour of the feed's own. The whole league runs on three
start times: `13:00`, `17:00`, `18:30`.

`stats_game_id` — the field that joins a league record to a Presto `game_id` — **starts
empty and is filled in when a game goes final.** It was empty on all 31 records when this
section was first written and, hours later, was filled on all 4 records whose games had
gone final and on none of the 27 that had not; each of the four matches a real Presto id.
So the strong join exists exactly where the record is most worth having, and everything
still to be played is matched on the record's start plus its two teams. That fallback is
exact rather than approximate because `wpbl_team` publishes `stats_team_id` (below): two
given teams meet at most once on a date, so the one two-game date in the schedule tells
itself apart. `LeagueGameIngestor` holds both tiers, and treats an ambiguous match as no
match.

**The fields issue #76 was filed for are declared and empty on every record.**
`attendance`, `game_duration`, `weather_conditions`, `game_mvp`, `player_of_game_note`,
`notable_moments`, `game_recap`, `away_starting_pitcher`, `home_starting_pitcher`,
`winning_pitcher`, `losing_pitcher`, `save_pitcher`, `game_broadcast_tv` and
`game_watch_scripps` are empty in `value`, `value_formatted` *and*
`simple_value_formatted`, on all 31 records, in the list endpoint and in a single-post
fetch alike — including on the four games that went final days earlier and whose other
fields the league did come back and fill in. Their ACF definitions show why they look
promising: `attendance` and `game_duration` carry `conditional_logic` gating them on
`game_status == final`, and `game_duration` documents its own format (`"Format: 2:47"`).
The league has built the form and not filled it in. They are the same category as the
player directory's `height`, `weight_lb`, `school` and `scouting_report` — treat them as
nonexistent rather than as data to wait for, and note that the league's own game pages
render none of them either. `LeagueGameRecord.UnpublishedFields` measures this on every
record captured, so the day it stops being true is a failing test rather than a discovery
nobody makes.

What the records **do** carry that the feed does not: the start above, `game_venue` (a
`wpbl_venue` post id — see below), `ticket_status` and `ticket_url` (30 of 31, a per-game
TicketReturn link), and two watch links that are all but constant — the YouTube one is the
league's channel on every record, and the ESPN+ one is the same catalog page on 18 of the
20 that have it, with only two naming a specific stream. There is also `game_description`,
a 30-to-50-word preview paragraph on 30 of 31 records; it is league-authored editorial
prose, and putting that on a stats reference site is a separate decision from putting
numbers on it. Nothing reads it.

### `wpbl_venue` and `wpbl_team`

`wpbl_venue` has one record — Robin Roberts Stadium, `1415 N Grand Ave E, Springfield, IL
62702, United States`, capacity 5,000, with a Google Maps URL and the stadium's own
website. **This is the fix for caveat 5**, where the feed's per-game venue strings are
blank on 29 of 33 entries and no two of the filled ones agree. The site renders this one
and never those.

`wpbl_team` has four, and each publishes **`stats_team_id`** — the same kind of exact,
league-published join key as the players' `stats_player_id`, and what makes the game
records' date match exact. Like it, it names one id per club: the regular season's. The
id each club plays the postseason under is in no record, and reaches its club through the
team alias table (caveat 55). They also carry `team_abbreviation`, the club's official hex
colours, an Instagram handle and a logo attachment id. The record's own title is the city
alone ("New York") where the feed gives the full club name ("New York Heights"), so this
collection is **not** a naming authority the way the player directory is — `Team.Name`
keeps coming from the feed. The colours are stored and rendered nowhere; team colour on a
stat page is a design decision (ADR-0004), not an ingest one.

### The `game_type` taxonomy

Recon 2026-09-05, prompted by ADR-0012. `wpbl_game` records are tagged from a real
WordPress taxonomy, and it is the only machine-readable source anywhere of which games are
postseason — the Presto feed has never emitted a `game_type` other than `regular` on any of
its fifty-nine games.

```
GET /wp-json/wp/v2/game_type?per_page=100
```

Five terms, served as one page (`X-WP-TotalPages: 1`), each with an `id`, `name`, `slug`
and a `count` of the posts tagged with it:

| id | slug | name | count |
| --- | --- | --- | --- |
| 47 | `regular-season` | Regular Season | 30 |
| 48 | `playoffs` | Playoffs | 6 |
| 49 | `championship` | Championship | 5 |
| 74 | `postseason` | Postseason | 11 |
| 46 | `exhibition` | Exhibition | 0 |

It is two-level rather than five flat buckets: `postseason`'s eleven posts are exactly
`playoffs`' six plus `championship`'s five, which is the structure a bracket would need
(ADR-0012 keeps Round as a separate, empty axis for it).

Captured daily under `wp/game-types/<stamp>-p<NN>.json`, alongside the four post types and
under the same cycle stamp. A taxonomy is not a post type, but WordPress serves it under
`wp/v2` with the same envelope, the same `per_page` maximum and the same `X-WP-TotalPages`
header, so capture asks for it exactly as it asks for `wpbl_game` — the collection is named
by its rest base rather than by a post type for that reason (issue #208).

**Every `wpbl_game` record carries its terms twice, and the second copy is the usable
one.** The post has a `game_type` array of term ids (`"game_type": [47]`) and a
`class_list` carrying the same terms as slugs (`"game_type-regular-season"`) — WordPress's
body classes, where a term in taxonomy `t` renders as `t-slug`. The id is the better key of
the two in principle, being immune to a rename, but resolving one needs the taxonomy above,
which is a separate collection on a separate cycle; the slug is on the record already. So
the boundary work reads the class list (issue #211), and the taxonomy itself is still read
by nothing.

**The postseason posts were tagged some time between 2026-08-10 and 2026-09-05.** The
archived collection of 2026-08-10 has `Playoffs Game 1` in `game_type: []` with no
`game_type-` class at all; on 2026-09-05 all 41 posts are tagged, and each of the eleven
postseason posts carries two terms — its round *and* `postseason`. A record tagged with
nothing is therefore normal for a fixture the league has posted but not finished filling
in, and must not be read as a regular-season game by default.

**Nothing reads the terms per game.** The taxonomy is captured ahead of any consumer
because capture is unrepeatable and the postseason it describes runs 2026-09-09 to
2026-09-22: what is not recorded in that window is gone. The join that would make it useful
per game is `stats_game_id`, which is `""` on all eleven postseason posts and fills only
once a game goes final (caveat 2).

## Implications for ingestion

- Archive at the **proxy** layer, and store `presto_data` intact — it is the raw upstream
  passthrough, and a normalizer is exactly where data quietly changes shape between
  seasons. Keep `source_updated_at` and `fetched_at` separately; they are not the same clock.
- Poll `/v1/games` for the schedule and `state` deltas, then pull boxscores for games whose
  `updated_at` moved. `state` gives `home_score`, `away_score`, `inning`, `half`, `outs`,
  `batter_id` without paying 82 KB per poll.
- Dedupe on `game_id`, and expect the provider to abandon an entry and mint a new id per
  game day (caveat 2). Group entries by matchup + start-time proximity, prefer the league's
  `stats_game_id` where it is filled and the newer `updated_at` where it is not, and never
  hide an entry that has progressed, scored, or produced a stat line.
- No player collection endpoint exists **on the proxy**, so the player universe has to be
  accumulated from boxscore `players[]` across games. Biographical detail — portraits,
  bios, birthdate, hometown, jersey — comes from the league's WordPress
  `wpbl_player` records instead, joined on `stats_player_id`. That is a separate source
  on a separate host with a separate cadence (daily, not per-game); a failure there must
  not block stats ingestion, and a player with no WordPress record still gets a page.

## Open questions

- Do `game_type` values other than `regular` appear (postseason, exhibition)?
  Canonicalize on `team_id`, never on name.
