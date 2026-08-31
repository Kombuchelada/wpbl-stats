# Pages declare their own freshness, and nothing purges

## Status

Accepted — 2026-08-13.

## Context

ADR-0002 put Cloudflare in front of the origin and said the edge cache is the scaling story
for reference pages. Nothing was ever built to make that true, which is #48. Eight days of
measurement after go-live say what it costs and — more usefully — what it does not.

**HTML is not cached at all, and the headline ratio hides that.** Cloudflare reports a
35–57% hit ratio, which sounds like a dial set too low. Decomposed over 8 days of raw
`httpRequestsAdaptive`, it is two unrelated populations averaged together: 10,528 asset
requests at 65% `hit`, and 11,217 HTML requests at **95% `dynamic`** — a status that means
the edge never considered caching them. The daily swing between 35% and 57% tracks the
asset/page mix as bot traffic ebbs, not anything about health. Two independent causes, both
true: the origin sends no `Cache-Control` on HTML, and the Free plan does not cache HTML by
default regardless of headers.

**The cost is latency, not load.** The origin renders at 36ms p50 and 99ms p90 across 5,430
logged page responses; 1,400 renders a day is nothing for this box. But measured TTFB from
one client was 72ms for an edge-cached asset against 162–223ms for pages, so roughly 130–190ms
of every page load is a round trip to `nyc3` that the edge would erase — worse for the 24% of
traffic that is not US, where Singapore alone is 3.9%. Separately, the five `522` bursts on
2026-08-06/07 were reader-visible errors only because there was nothing cached to serve in
the origin's place.

**Purge-on-bump — the obvious design — is dead on measurement.** The plan that suggests
itself is to hang a Cloudflare purge off the data version the output cache already varies on.
`DataVersions.BumpIfChangedAsync` documents that "a no-change ingest leaves the version (and
therefore every cached page) untouched", and that is not what happens in production. Sampled
2026-08-13 at 14:00Z, with no games in progress, the version advanced **once every 60
seconds without exception** — `16295 → 16296` at 14:07:57, `→ 16297` at 14:08:57 — and one
cycle bumped twice. The lifetime counter stood at 16,297 over ~8.3 days, ~1.36/minute.

The cause is provenance. Capture writes a new `rest/games/<capture-timestamp>.json` every
poll; ingest stamps `GamesIndexSnapshotKey` on all 39 games from it; that key *is* the
capture timestamp, so it differs every cycle even when no stat changed, `ChangeTracker.HasChanges()`
is always true, and the version always bumps. A purge wired to it would purge the whole zone
1,440 times a day on a quiet morning — strictly worse than not caching. The same defect means
the origin output cache is flushed every 60 seconds, so the benefit claimed at `Program.cs:19`
("far cheaper than re-rendering a page's queries") is realised for at most one minute at a time.

**Route shape is the wrong axis for tiering.** The tempting split is short TTLs for `/` and
`/leaders/*`, long for `/games/*`, `/players/*`, `/teams/*`. Human page views over 8 days
(2,690, counted by RUM-beacon IPs per `deploy/ANALYTICS.md`) say why that fails: players and
teams are 41% of reads, and during a season a player's page changes whenever any of her
team's games completes — most nights. It looks settled by route and is not.

**And the win available today is small, which shapes how much machinery is justified.**
`Seasons` holds one row, "Womens Pro Baseball League 2026". Nine games are Final, 31 are Not
Started, the season ends 2026-09-06. So "settled content" is nine pages, and 44% of human
reads go to `/` and `/leaders/*`, which can never be settled mid-season. `/about` is 1.8% of
reads — caching it for a week saves about six renders a day.

Free-plan entitlements, checked 2026-08-13: Cache Rules are available, capped at **10 per
zone**; Edge TTL, Browser TTL, cache eligibility and serve-stale-while-revalidating are
all-plan settings; **disabling RFC 7234 adherence is Enterprise-only**, so Cloudflare honours
our `Age` header. Always Online is not the resilience answer — on Free it crawls via the
Internet Archive once every 30 days and cannot serve dynamic content.

## Decision

**Each response states its own freshness, computed from the domain state the page already
loaded. Cloudflare is told to respect that and nothing else. Nothing purges.**

1. **An owned type computes freshness**, mapping a page and the domain state behind it to a
   TTL, called from one place. A page's freshness is the *minimum* over everything it draws
   on: a `/games/{id}` page is settled when its game is settled; a player is settled only
   when every game she could appear in is; a leaderboard aggregates the league and is never
   settled mid-season. Scattering this across page components was rejected because the
   failure mode is silent — a page that forgets is wrong for hours and nothing notices.

2. **`s-maxage` varies by tier; `max-age` is flat at 30 seconds.** The edge cache is the one
   we can purge and it does the real work. The browser cache cannot be reached at all — a
   reader holding a corrected number keeps it, and reload does not always help — so it is
   held on the tightest leash the mechanism allows, never scaling with the tier.

3. **One permissive Cache Rule**: HTML eligible for cache, edge TTL respecting origin
   headers, serve-stale-while-revalidating on. The knowledge lives where the game state
   already is, one of ten rules is spent instead of several, and no rule list has to be kept
   in sync with a route list as seasons turn over. (Amended by #99 — see Consequences.)

4. **No purge, of anything, on any data change.** See Context. Purge-on-*deploy* is a
   different animal — deterministic, rare, already a scripted moment — and stays available
   for genuinely static content, but it is not part of this.

5. **The data version is fixed to mean what it claims**: provenance columns are excluded from
   the change check, so the version answers "would a reader see something different?".
   Writing the snapshot key only when some other field changed was rejected — it would record
   the wrong snapshot as a row's source to protect a cache, and #64 is open precisely because
   provenance is under-served.

6. **Caddy strips `Age`.** The origin output cache's entry age and the edge's freshness
   window measure different things for different purposes; left in place, a response arrives
   at the edge already stale and never caches.

7. **Ship at 60 seconds uniform.** Long TTLs are not configured now. The destination — a
   year for pages from a completed season, a day for settled-this-season — is recorded here
   so it is not re-litigated in September, but the ceiling today is a decision about nine
   pages.

## Considered options

**Purge-on-bump.** Rejected on measurement rather than on taste; see Context. Worth recording
because it is the design anyone will propose first, and the reason it fails is invisible from
the code.

**Tiering by route shape, in Cloudflare rules.** Rejected because it gets player pages wrong,
which is 22% of reads, and because it needs a human to rewrite rules each September as a
season completes. The state-driven version widens its own tiers with no one touching it.

**Always Online for the `522` case.** Rejected: the Free-plan crawl is monthly and via the
Internet Archive. Serve-stale off our own cache is the mechanism that actually covers it.

**Dropping the origin output cache once the edge is doing the work.** Rejected because `/`
and `/leaders/*` stay on short TTLs permanently and benefit from it most.

## Consequences

**Stripping `Age` removes a safety net, and that makes point 7 load-bearing.** The output
cache stores the whole response, headers included, so a page rendered at T with a long
`s-maxage` is replayed later carrying that same full-length header — and with `Age` stripped
the edge cannot tell it is re-reading an old response. Effective staleness becomes
output-cache age *plus* edge TTL rather than the larger of the two. At 60 seconds uniform this
is bounded by the version key and harmless. It is the thing that bites when the tiers widen,
and widening them without addressing it is the mistake this paragraph exists to prevent.

**"Settled" is revocable, and the design has to survive that.** #87 (a real second game
between the same two teams within two hours) and #49 (suspended games finished on a later
date) both describe games changing after they looked final. A flat 30-second `max-age` is
what makes this safe in the browser: under a tier-scaled `max-age` a reader would hold a
superseded box score for hours with no way to correct her.

**Fixing the version bump changes what the output cache does.** Entries will live far longer
than 60 seconds, which is the point, and the 39 UPDATEs per poll stop being the thing that
invalidates them. The write itself remains — provenance is still recorded every cycle — so
this reduces render work, not database work.

**The measurable win this season is small, and the honest reason to ship it is next season.**
Nine settled pages, and 44% of reads pinned to content that can never be settled while the
league is playing. What is being bought now is a mechanism that hands over long TTLs for free
when the 2026 season closes and every one of its game pages becomes a permanent archive
without a rule being edited.

**Amended 2026-08-13 by #99: the rule count is two, not one, and the second one is not a
tier.** Decision 3 spends one rule because tiering by route shape needs several and has to
be rewritten each September. That reasoning is untouched. What it did not cover is the
traffic that is not a page at all: 7.5% of the zone's requests are 404s, and the paths they
ask for — `/wp-admin/install.php`, the `wlwmanifest.xml` sweep — carry an extension, which
is exactly what the one rule's expression excludes. So a second rule covers the
extension-bearing paths, and its only job is to hold a 404 long enough that the flood stops
reaching the origin. Splitting it that way is also what lets the two 404 lifetimes differ,
which they must: every route this site serves is extensionless, so a 404 under the second
rule can never become a page and is held for an hour, while a 404 under the first can be a
page half an ingest poll early and is held for the same minute as everything else. The
second rule does not grow as routes are added — it is defined by not being a route — so
Decision 3's real commitment, that the rule list never tracks the route list, still holds.

**Amended 2026-08-31 by #171: a game that disagrees with the official box score is now
settled.** `Settlement.IsSettled` excluded one, on the grounds that its numbers were being
held back and were therefore expected to change. ADR-0011 stopped holding them back — the
lines a disagreement names publish the league's own figures — so what was left was a game
the league had finished with, carrying a report about this site's reading of it, and
settledness is a claim about the first and not the second (CONTEXT.md, "Settled"). Three
things follow. Such a game's own page, and its teams', move up a tier; a season whose only
unsettled games were these ones now settles, which is decision 1's minimum working as
designed. Nothing is observable today, because decision 7 ships the tiers uniform at 60
seconds. And `SettledSeasonOver` loses the accidental protection it had — a new
disagreement used to unsettle the season under a page held on that tier, and now nothing
does, so a completed season can have a line flip between the two records under a
year-long page. The parser half of that is a deploy, and decision 4 keeps purge-on-deploy
available for exactly this; the provider-republishes half is not, and is the case to answer
before the tiers widen (#120). The note on `PageFreshness.EdgeTtls` carries the same list.

**ADR-0002's claim that "the edge cache is the scaling story for reference pages" is not
retracted, but it was aspirational when written** and is what this ADR makes true. The
topology decision there — one droplet, Compose, behind Cloudflare — is untouched.
