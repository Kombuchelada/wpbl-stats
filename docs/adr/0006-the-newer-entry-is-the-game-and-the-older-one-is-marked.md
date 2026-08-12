# The newer entry is the game, and the older one is marked rather than deleted

## Status

Accepted — 2026-08-12.

## Context

The provider abandons a game's original schedule entry shortly before first pitch and mints
a new `game_id` for the game that is actually played (api-recon caveat 2). The abandoned
entry is never updated again, so it reads `Not Started` for ever. It happens roughly once
per game day: the games index carried 32 entries when the season opened and 37 by
2026-08-09, against 30 games played.

Everything downstream of the schedule was already safe — `TeamGames.CountAsync` counts only
games `GameStatus.IsFinal` accepts, so an abandoned entry reaches no threshold, no season
aggregate and no leaderboard, and Standings are the league's own published table. What was
wrong was the reading: the schedule rendered 37 rows, a reader could not tell which of two
identical-looking rows was the game, and each dead entry had its own box score page
returning `200` with no lineups, no plays and no linescore — every one of them advertised in
`sitemap.xml`.

So the site has to decide which of two entries is the game. Three things make that decision
worth writing down rather than encoding once in a query.

**There is no single rule that is both right and available in time.** The league's own game
records name the entry that was played, in `stats_game_id` — but only once the game is
final, roughly three hours after the fork. For the hours in between, and for the 30–50
minutes when *both* entries read `Not Started`, the only evidence is the feed's own clock:
the replacement is born carrying a newer `updated_at` than the abandoned entry's last touch,
and the abandoned entry is never touched again. One source is authoritative and late; the
other is available immediately and is an inference of ours.

**A naive version of the rule hides a real game.** `v7zr9elz0xc5lqbw` (Aug 5) went `Final`
in place with no replacement ever minted. "A played game always forks" is not a rule.

**The abandoned entry is not nothing.** Before the fork it *is* the game — the only entry
there is to render — and it is a real thing the provider said, sitting in an Archive that is
append-only by construction (CONTEXT.md, "Archive").

## Decision

**The site works out which entry is the game on its own, prefers the league's ruling over
its own inference, and marks the loser rather than deleting it.**

Concretely:

1. **Two tiers, league first.** Where the league's records name an entry by
   `stats_game_id`, that entry is the game and every other entry for the fixture is
   superseded by it. Where they do not, the entry with the newest `updated_at` is the game.
   Tier 1 is a fact stated by the party that decides what the game is; tier 2 is a reading
   of the feed, and it never overrides tier 1.

2. **Tier 2 may only hide an entry that has gone nowhere.** An entry the clock has ruled
   against is superseded only if it is `Not Started`, scoreless, and carries no stat line.
   An older clock is a good reason to believe an entry was abandoned and a poor reason to
   hide a game, and this is what makes acting on an inference acceptable at all.

3. **The whole mapping is recomputed on every run, never latched.** Recomputation is what
   makes the site self-healing: a call made from the clock alone during the ambiguous window
   is revised the moment the league publishes its ruling. A latched decision would be right
   most of the time and permanently wrong the rest.

4. **The superseded entry stays in the database, marked.** It is not deleted, now or later.
   Derived state is a reading of the Archive rather than an edit of it, and deleting the row
   would make the database disagree with the bytes it was derived from. What changes is what
   is rendered: the schedule, a team's game list and the sitemap all omit it.

5. **Its box score URL redirects, permanently, to the game that was played.** 301 rather
   than 404, because these URLs have been in the sitemap since the season began and the
   ranking signal they have accumulated belongs to the game a reader was looking for; and
   rather than the current 200 on an empty page, which is the bug.

6. **It gets no explanatory page.** Unlike a withheld line (ADR-0005) there is no number in
   doubt to explain, so the disclosure obligation is met by the provider-quirk registry and
   by landing the reader on the real game.

## Consequences

A fork occurring after this ships is absorbed within one ingest cycle, with no game id ever
added to a list by hand — which is the point, because the season has one more of these
coming on every remaining game day.

No stat, threshold, leaderboard position, season aggregate or standings value changes as a
result of any of this — and nothing downstream was changed to make that true. Marking an
entry does not remove it from any aggregate: `TeamGames.CountAsync` still filters on
`IsFinal`/`CountsInStandings` alone, derived lines still feed season totals, and a
quarantined game is still listed. The reason no number moves is that the entries this hides
are ones that produced none. On the tier-2 path that is guaranteed by guard 2. On the tier-1
path it is not guaranteed but observed: the league names the entry that was played, and the
entry it thereby demotes is one the provider abandoned before first pitch. Tier 1 is
deliberately not guarded, because the league's ruling is the authority and a guard would be
this site overruling it — but the honest statement of the invariant is "superseded entries
have carried no numbers", not "they cannot".

### Where this can still be wrong

**A real second game between the same two teams within two hours would be hidden.** The
grouping window has to be two hours wide to hold a fork whose two entries the zone
correction pulls an hour apart (caveat 22), and a rainout makeup or a suspended-game
completion is classically scheduled about that far from the regular game. Both entries would
land in one group; the live game carries the newer clock, and game 2 — `Not Started`,
scoreless, no lines — passes guard 2. It would return once the league published a record for
it, because two league-confirmed entries in one group make this decline to hide either, but
until then it would be missing from the schedule, the team pages and the sitemap. The
inaugural season's two-game dates are 5.5 hours apart so nothing comes near it today, and
suspended games are #49, uninvestigated. This is the residual risk of the window, recorded
rather than solved: #87.

**A permanent redirect cannot be retracted.** Point 3 bounds a wrong tier-2 call to hours on
the server, but the 301 it issued is cached by browsers and consolidated by crawlers for far
longer. Serving 302 until the survivor is league-confirmed and 301 after would match the
confidence the code actually has; 301 throughout is what #16 specified, and the trade is
recorded here rather than made quietly: #88.

Beyond those, the site can be wrong for the length of the ambiguous window: if the provider
ever minted a replacement carrying an *older* clock than the entry it replaced, tier 2 would
name the wrong survivor until the league's ruling arrived. It has never done so across seven
observed forks, and a set where any entry has no clock at all is treated as no answer rather
than as an old one.

`IsLeagueConfirmed` is the one latch here, and it is one on purpose — the ingestor that
writes it is update-only, and a record that stops naming a row is indistinguishable from a
collection nobody has captured yet. The cost is that a league correction re-pointing a
`stats_game_id` at the other entry of a fixture would leave both flagged and both rendered,
with no fix short of clearing the column by hand.

The vocabulary is deliberately not "ghost". That word already means the provider's other
habit — serving an entry with its team fields blanked — and the two coincide on exactly one
entry of the inaugural season and are otherwise unrelated. CONTEXT.md defines "superseded
entry" separately for that reason.

`LeagueGameIngestor` gains something on the way past: with superseded entries out of its
date-and-teams candidate set, a real game beside an abandoned twin is no longer an ambiguous
match, so it gets its stadium and ticket line as soon as it starts rather than only once it
goes final.
