# The postseason is a phase, and no total spans two

## Status

Accepted — 2026-09-05.

## Context

The inaugural regular season is thirty games — fifteen a side, 2026-08-01 to 2026-09-06 —
and it ends the day after this is written. The postseason begins on 2026-09-09 and runs to
2026-09-22: all four clubs qualify, nobody is eliminated by the table, and the seeds meet
in two best-of-three semi-finals (Series A is 1v4, Series B is 2v3) whose winners play a
best-of-five WPBL Championship. Every game is at Robin Roberts Stadium and every game is on
ESPN. Series A is already seeded with two regular-season games left to play.

The site has no concept of any of this. `Game` carries two fields that were built for it and
are read by nothing: `GameType`, the provider's `game_type` string, and `IsPostSeason`, whose
doc comment says outright that "the postseason is what it is for". Both are ingested at
`GamesIndexIngestor.cs:125` and `:153` and then never mentioned again — no query, no page, no
test. What every total actually gates on is `Game.CountsTowardSeasonTotals`
(`Game.cs:37`), which is `CountsInStandings && GameStatus.IsFinal(Status)` and says nothing
about phase.

So the default behaviour, on 2026-09-09, is that postseason lines are summed into season
totals, ranked on both leaderboards, and folded into the **Qualified player** denominator —
silently, with no disagreement to catch it, and cached at the edge. There is no mechanism
anywhere that would notice.

The obvious fix is to gate on the flag the provider already sends. The evidence says that is
not enough on its own. Across all fifty-nine games in the live feed, and all fifteen
games-index fixtures in the repo, every single game reads `game_type: "regular"`,
`counts_in_standings: true`, `presto_data.eventTypeCode: "regular"`,
`presto_data.eventTypeDescription: "Regular Season"`, and
`presto_data.eventType.isPostSeason: false`. Those five constants are the entire postseason
vocabulary the games payload has. There is no series, round, bracket, tournament, matchup,
seed or game-number field in `/v1/games`, in `/v1/games/<id>`, or in `state`. Query
parameters are ignored — `?game_type=postseason` returns the unfiltered body byte for byte —
and `/v1/seasons/<sid>/standings?scope=postseason` refuses with `scope must be overall`.
`docs/api-recon.md:1796` has carried the open question "do `game_type` values other than
`regular` appear?" since the recon was written, and it is still open, because the feed has
never once emitted anything else. We have no evidence the provider will flip those flags,
and no way to obtain any before the first pitch on the 9th.

The league's own WordPress site is a second provider and it does have the vocabulary. There
is a real `game_type` taxonomy at `/wp-json/wp/v2/game_type` with five terms —
`regular-season` (47, thirty posts), `playoffs` (48, six), `championship` (49, five),
`postseason` (74, eleven), `exhibition` (46, none) — and all eleven postseason fixtures are
already posted with dates, times and venue. Two things limit it. We do not capture that
endpoint at all: `LeagueSite.cs:33` builds `/wp-json/wp/v2/{postType}` and the taxonomy is
not a post type. And every one of the eleven has `stats_game_id: ""`, which is the join to
the Presto feed and which caveat 2 says fills only once a game has gone final. `Playoffs
Game 1` is in the corpus today, post 5753, and `LeagueGameIngestor.Match` returns null on
both branches for it — blank teams, no start time — so it lands in the `Unmatched` count at
`LeagueGameIngestor.cs:66` and is dropped without a word.

The league does not split its own stats. `womensprobaseballleague.com/stats/` renders one
table headed "2026 Regular Season — Stats through Sep 5, 2026" with no scope selector, and
the client bundle behind it contains no `scope`, `postseason` or `game_type` string. Whether
they will add one is unknown. Baseball-Reference, which is the model this site is being held
to, has split postseason from the regular season for as long as it has existed: separate
tables, separate totals, and postseason excluded from the career line.

There is a schema obstacle. `SeasonBattingLine`, `SeasonPitchingLine` and
`SeasonFieldingLine` each carry a unique index on `(SeasonId, PlayerId)`
(`WpblDbContext.cs:159`, `:168`, `:177`), and `SeasonAggregator` groups on
`(Game.SeasonId, PlayerId)` at `:78`, `:142` and `:186`. One player cannot hold both a
regular-season row and a postseason row as the schema stands.

Three other answers were considered.

**Gate on `IsPostSeason` alone and ship.** One line, correct the moment the provider sets the
flag, and worthless if it never does. The whole risk here is a silent pollution of published
totals; an answer that depends on unobserved provider behaviour does not address it.

**Wait and see what lands on the 9th, then fix.** Cheapest, and it is what the evidence would
support if the failure were loud. It is not: a postseason game folded into a season total
produces no disagreement, no quarantine, and no alert. It produces a slightly larger number
on a page that is already cached at the edge for as long as its freshness tier allows, and
the first person to notice is a reader who knows the league better than the site does.

**Keep phase out of the aggregate key and filter at each read site.** It avoids a migration.
It is also the precise drift `RecomputeFieldingAsync`'s comment exists to warn about, and
ADR-0011 rejected the same shape for the same reason: put the same filter in the aggregator,
the player game log, the team page and `LeagueFigures`, and the one site that forgets it
renders a wrong total with nothing to show for it.

## Decision

**A game belongs to exactly one phase, and no published total ever spans two.**

Six parts.

**Phase is `RegularSeason | Postseason | Exhibition`, and it is ours.** It is derived from
what the two providers say but it is not either provider's field: `isPostSeason` is a Presto
fact and `game_type-playoffs` is a WordPress fact, and Phase is the site's own reading of
them, in the same way a **Superseded entry** is a reading of the Archive rather than a field
in it. `Exhibition` is declared now because the taxonomy already has the term and adding an
enum value later is a migration.

**Round is a separate axis, and it is empty.** The taxonomy is two-level — `postseason`'s
eleven posts are exactly `playoffs`' six plus `championship`'s five — and that structure is
what a bracket would need. It is deliberately not folded into Phase. If Phase carried rounds,
every aggregate would have to remember to sum Playoffs and Championship together, and the one
that forgot would be silently half-right; keeping Round separate and nullable also means the
bracket, when it is built, is not a migration of totals.

**Phase is decided by three signals in priority order, and the third is the one that
matters.** A game is postseason if the provider says so — `eventType.isPostSeason`, or
`game_type` anything other than `regular` — and otherwise if its scheduled start is past the
end of the regular season. The provider flags are authoritative when present and are expected
to be absent; the date is the backstop that makes their absence survivable.

The boundary is a stored fact, not a constant. It is not `season.endDate`, which the feed
gives as `2026-11-15` — that is the season's outer bound, two months past the Championship,
and gating on it would classify every postseason game as regular and buy nothing. It is the
last regular-season game: `max(game_date)` over the CMS posts tagged `regular-season`, which
is `20260906`, with `Curation/ScheduledStartCorrection.cs`'s pattern as the fallback if the
taxonomy cannot be read. This is the one place in this decision where being wrong is silent,
which is why it does not depend on a flag nobody has seen.

**Phase is stored on `Game` and a change to it recomputes.** It has to be a column —
`SeasonAggregator` filters in SQL, and a computed property would need `Season` loaded at every
read site. The cost is that a game classified by the date backstop and later reclassified when
the provider finally sets its flag would leave stale totals behind, because aggregates recompute
on boxscore ingest and not on games-index ingest. So a phase change triggers the recompute
directly. Ingest is repeatable by definition; a reclassification that does not propagate breaks
that promise.

**Phase joins the aggregate key.** `(SeasonId, Phase, PlayerId)` replaces `(SeasonId,
PlayerId)` on all three season-line tables. The entities, the rate maths and every computed
property are unchanged — a postseason slugging percentage is computed identically to a regular
one. Parallel `Postseason*` tables were the alternative and buy nothing: they duplicate three
entities and double every future change to any of them. The consequence of the key change is
that every existing read must now name a phase, which is the point — it makes "which phase is
this total?" a question that cannot be left unanswered by accident.

**Leaderboards are regular-season, and there are no postseason leaderboards.** Both the
ranking and the **Qualified player** denominator count regular-season games only, so
`TeamGames.CountAsync` becomes phase-aware and the qualification bar freezes on 2026-09-06.
This diverges from Baseball-Reference, which does run postseason leaderboards, and the reason
is sample size: a club plays at most eight postseason games and possibly two, and a rate-stat
board over two games ranks whoever got hot. Postseason totals appear on player and team pages
and nowhere else. Revisit alongside the bracket.

**Career totals are not built, and postseason is excluded from them anyway.** There are no
career totals today — everything is single-season and #19 parks the multi-season UI — and with
one season played, career and season are the same numbers. The rule is adopted here, ahead of
the thing it constrains, so that whoever builds career totals inherits it rather than deciding
it again. Career is the second axis and it can be added later without redoing this one.

## Consequences

**The site says something the league's own stats page does not.** A postseason line and a
regular-season line are different numbers about the same player, and this site will show them
separately while `womensprobaseballleague.com/stats/` shows one table. That is the intended
divergence and it is the first time the site's presentation of a figure differs from the
league's rather than its derivation of one. If the league later adds its own split and draws
the boundary differently, this ADR is what has to be reconciled against it.

**The date backstop is a judgement, and it is visible in the data.** A game is postseason
because it is scheduled after the sixth of September, not because anybody said so. That is
sound for 2026, where the regular season is a closed thirty-game block that has already been
played. It is not sound in general: a suspended regular-season game finished on a later date
would classify as postseason, and **Settled** is explicitly revocable for exactly that reason.
Nothing in the 2026 schedule triggers it — no game is currently suspended — but the priority
order is what contains it, and a provider flag or a CMS term arriving later overrides the date
rather than being overridden by it.

**The bracket is deferred, not designed.** A series record — "Series A, San Francisco leads
2–1" — is a computed number of the same class as a table position, and CONTEXT.md's
**Standings** entry says plainly that the league's table is the one place a number is taken
rather than rebuilt, because an invented ordering is worse than none. Unlike the standings
there is no postseason table to take: the standings endpoint refuses `scope=postseason`
outright. So a bracket would be the first standing-like number this site computes, and that is
an amendment to the model rather than a feature. Until then, postseason games render as games
in date order and the reader counts.

**Capture has to start before anything reads it.** `/wp-json/wp/v2/game_type` is added to the
captured collections now, in the same pass as this decision, even though Round is empty and
nothing consumes the terms. Capture is unrepeatable: what is not recorded between the ninth
and the twenty-second is gone, and the taxonomy is the only machine-readable source of the
words "Championship Game 3". This is the capture-first rule doing the job it exists for.

**Unmatched league game records become visible.** Eleven postseason fixtures will sit
unmatched until each one goes final and `stats_game_id` fills — which is correct, and
indistinguishable in a log line from the join breaking on a game that should have matched. The
count surfaces where a person can see it. Not an alarm; a number that can be noticed going
wrong.

**Vocabulary changes.** CONTEXT.md gains a **Phase** entry, and **Qualified player** needs
amending: its denominator is "every game her team has completed" today and becomes every
regular-season game. **Stat family** should be checked while it is open — Phase is a third
orthogonal axis and the entry's insistence that the batting/pitching axis is permanent must
not be read as a claim that it is the only one.

**`docs/api-recon.md` gains two fields and two drifts.** `presto_data.eventTypeCode` and
`presto_data.eventTypeDescription` are registered — `eventTypeCode` was previously dismissed
as "redundant with fields already stored" at `:588` and is not redundant any more.
Separately, and unrelated to the postseason: `/openapi.yaml` and `/docs` now return **401**
where the doc says they are fetchable unauthenticated, and `standings.calculation_version` is
now `baseball-v4` rather than `baseball-v3`.

**Nothing about capture-first, the Archive, reconciliation or line source changes.** A
postseason line is derived, proved and published by exactly the machinery a regular-season line
is. This decides which bucket the number is summed into, and nothing about where the number
came from.

## Amended 2026-11-15 by #249: there is a postseason table, and the bracket's premise goes with it

The Consequences say "there is no postseason table to take: the standings endpoint refuses
`scope=postseason` outright." The refusal is real, but the conclusion drawn from it is wrong.
The provider files the postseason under a season of its own (`i6lv598xq7fqc0z7`), and that
season's standings answer at the default overall scope like any other season's. The Archive
holds 247 snapshots of that table, 2026-09-09 to 09-23: the four clubs under their postseason
team ids with their postseason win–loss (`docs/api-recon.md` caveat 55).

What this changes:

- **The home page shows the regular season's table, chosen by phase.** Ingest stores the
  playoffs' table like any season's, so a page reading "the newest season with a table"
  showed the playoffs all autumn (#239). The page now takes the latest season that holds a
  regular-season game and has a table. Through the gap between a new season's first game and
  the league's first table for it, it keeps the previous season's final table rather than
  going blank (#249).
- **The bracket's deferral loses one of its two reasons.** "A bracket would be the first
  standing-like number this site computes" assumed nothing could be taken. A postseason view
  can now take the league's own playoffs table instead. Whether that table is enough to
  stand in for a bracket (series, rounds) is still open; it is parked as #252. The rest of
  this decision stands: postseason is a phase, and no total spans two.
