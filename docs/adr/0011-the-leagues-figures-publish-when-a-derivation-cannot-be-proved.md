# The league's figures publish when a derivation cannot be proved

## Status

Accepted — 2026-08-31. (The `reconcile-archive` → `publish` → `deploy` jobs named below
were GitHub Actions jobs; since 2026-11-15 the same gate is `scripts/check.sh`'s archive
gate, and `scripts/ship.sh` refuses a commit without it — [ADR-0013](0013-ci-is-local-and-github-only-records-the-verdict.md).
What this ADR decided about the gate is unchanged.)

## Context

Reconciliation has one response to a derived line it cannot prove: withhold it. A
disagreement naming a player costs her line; one naming nothing costs the whole game, and
the game is held out of season totals and leaderboards until a later Snapshot reconciles.
That response has been the whole design since #6, and it is why the site can say every
published number was rebuilt from the play-by-play and checked.

The premise underneath it was that a disagreement is usually ours to fix. It no longer is.
The last seven caveats recorded, 41 through 47, are every one of them a defect in the
league's play-by-play, found in the eleven days to 2026-08-31: a play row opened and left
empty (41), a post-final revision that renumbers every sequence after it (42), two
interference calls typed differently from each other and neither typed as what it is (43),
a dropped third strike carrying three events in the batter's own clause (44), a fielder's
choice doing the same (45), a clause published with its verb gone and the name printed
twice (46), and a feed that goes on naming a batter who was substituted out (47).

Two of those reach no parser change at all. `dtksss0az7dpa97f`'s empty plays and
`mksw641s8uwrx6vp`'s corrupted clause hold stats that were never published, so there is
nothing to read; both are exempt from the archive gate by a detector read off the payload,
and both are still quarantined today, withholding 86 player lines between them. The
exemption buys the deploy and not the reader: it exempts a game from *clean*, never from
withholding, so the totals stay short and `/quarantine` explains why.

The cost of holding the line is now visible in three places. It blocks shipping —
`reconcile-archive` gates `publish`, `publish` gates `deploy`, and three unrelated games
held main all of 2026-08-31 until #162, #163 and #164 cleared them (#161). It has produced
a standing apparatus: a healthchecks switch pinged from inside the ingestor, a nightly
sweep, an investigation session on Homelab, a rendered page, and ADR-0005's two-layer
explanation map. And it takes the sessions: most work landed this month is a parser chase
against a feed that keeps inventing new ways to be wrong.

The thing that makes another answer available is that the league's own box score is in the
same payload, and it is nearly complete. `BattingLine` carries all fifteen of the
categories `DerivedBattingLine` does; the only field the derivation adds is
`PlateAppearances`. `PitchingLine` matches `DerivedPitchingLine` field for field with
innings as a string, and `Innings.ToOuts` already converts it. So for every figure the
season aggregates, the leaderboards and the player and team pages publish, there is an
official value sitting next to the one we could not prove.

There is also precedent in this repo, load-bearing and documented.
`SeasonAggregator.RecomputeFieldingAsync` sums the *official* per-game lines, because
fielding is taken and not rebuilt, and its doc comment names the two consequences that
follow: a quarantined game still contributes to fielding, and finality has to be asked for
explicitly rather than inherited from a derived line's existence. Fielding has been living
under this decision since it was first shown (`8221b59`, 2026-08-16), without anybody
calling it a compromise.
ADR-0010, accepted the same day as this one, went further and let the official line decide
*whose* plate appearance a play was. The box score already has authority here. What follows
extends it from a name to a number.

Three other answers were considered.

**Keep withholding and keep fixing the parser.** It is the status quo and it works, in the
sense that every game that has ever failed the archive gate for a parser defect was fixed.
It costs what it has been costing, and caveats 39–47 say the rate is rising, not falling.

**Widen the payload-derived exemption.** Caveats 41 and 46 each got a detector that reads
the defect off the payload and excuses the game from the gate. Generalising that unblocks
deploys and nothing else: the lines stay withheld, the totals stay short, and each new shape
the feed invents needs a new detector written by hand. Two exist; 43, 44 and 45 each nearly
wanted a third.

**Stop deriving and republish the box score.** It would resolve everything in this ADR by
deleting the reason the project exists. The derivation is what produces plate appearances,
play-level pages, the TrackMan surface and every split that is not in the official line, and
it is the whole of what distinguishes this site from the feed's other consumers.

## Decision

**Where a derived line cannot be proved, the site publishes the league's official figures
for it rather than publishing nothing. Reconciliation keeps running, keeps classifying and
keeps reporting; it stops deciding whether a number reaches a reader.**

Five parts. The last two are the ones that keep this honest, and they are narrower than the
first draft of this ADR proposed.

**The fallback is per line, not per game.** Batting and pitching join fielding's model: a
line the derivation proved publishes as derived, and a line it could not publishes from the
official box score. A game no longer has a state that removes it from season totals — what
varies is which record each line came from.

`PlateAppearances` is the one figure with no official counterpart, and it is reconstructed
as AB+BB+HBP+SF+SH rather than left blank. That is short by any plate appearance ending in
catcher's interference, which the box score charges to the catcher's fielding line and not
to the batter — and the reason it is a footnote rather than a defect is that the Archive has
no such plate appearance in it. `catcher_interference` is nonzero in none of the 31,627
captured objects, and the key is not emitted at all, which is caveat 37's behaviour for a
zero. The day it fires, one player's PA is one short and every other figure on the line is
exact. Recorded so that a future reader finding a PA that does not add up has the answer
here rather than deriving it again.

**The choice is resolved once, into its own table.** `PublishedBattingLine` and
`PublishedPitchingLine` are written at ingest from whichever record won, each row carrying
which one it was. Aggregates and pages read those and nothing else.

The two source tables keep their exact meanings, which is the point:
`DerivedBattingLine` still means "derived from the play-by-play and proved", so a row in it
is still evidence that a derivation succeeded, and `BattingLine` still means "what the
league published". The rejected alternatives were writing official figures into the derived
tables — which costs those tables their meaning and makes their names false — and
coalescing at each read site, which puts the same fallback in the aggregator, the player game
log and the team page, where one site missing it renders a short total with nothing to show
for it. That is the precise drift `RecomputeFieldingAsync`'s comment already says it exists
to prevent. The cost is a third table repeating fifteen columns, which is what #66 is open to
collapse into an owned type.

**Disclosure is page-level, not per figure.** A page whose figures include the league's says
so, once, in a notice; the rewritten successor to `/quarantine` lists which games and why.
Individual figures carry no marker, and neither do leaderboard rows or season totals.

This is the lightest of the three options considered and it is chosen knowing what it gives
up: a single figure read out of its page — hotlinked, screenshotted, quoted by an assistant,
lifted into a meta description — carries no indication of where it came from. Marking every
figure was the alternative, and on a season where most games fall back it turns a leaderboard
into mostly marker for a distinction most readers will not act on. The notice is the
contract; anything that extracts a number from a page leaves the contract behind, and that
is a known limit rather than an oversight.

**The gate narrows instead of going.** `reconcile-archive` keeps blocking `publish`, but
only on disagreements `QuarantineCauses` attributes to this site's own reading —
`matches no rostered player`, `is on neither roster`, `no boxscore entry`. A disagreement
attributed to the feed no longer blocks anything, which is the case that has actually been
holding deploys: three unrelated games held main all of 2026-08-31, and the two still
quarantined are both the feed's. Removing the gate outright was considered and rejected;
what the gate is for is catching a parser regression against real Archive data, and that
purpose survives the rest of this decision intact.

**An unattributed disagreement passes the gate and becomes a finding.** A bare
`derived 9, boxscore 6` carries no cause — ADR-0005 puts that shape at roughly half of real
disagreements, and it was all twelve of `qik38y6p8336rqzc`'s — so failing closed on it would
leave the gate as blocking as it is today and spend the narrowing above for nothing. It
passes. In exchange the nightly sweep treats it as a **finding** rather than a clean
heartbeat, so somebody is still told; what changes is that being told no longer stops a
release. Blocking a deploy and telling a human are separated here deliberately, and that
separation is the whole shape of this ADR.

## Consequences

**The strongest claim this site makes gets weaker, and the wording has to change with it.**
"Every number here was rebuilt from the play-by-play and checked against the official box
score" stops being true of every number. What replaces it is narrower and still true of
nothing else in this league's ecosystem: every number is either rebuilt and proved, or the
league's own, and every page carrying the second kind says so. `/about` and the page that
is `/quarantine` today both need rewriting; the second is no longer a list of what is
missing but a list of what is the league's. Note the weaker verb — the site says which
*per page*, not per figure, and `/about` must not promise more than the notice delivers.

**The loud failure that finds our own bugs gets quieter, and that is the real cost.** The
fielder's choice of caveat 45 and the phantom names of #147 and #79 were found because a
total disagreed and the site refused to publish. Refusing to publish is exactly what this
removes. The derived figure is still computed and still compared, so the signal survives in
full — but for the ambiguous half it now arrives in a report rather than in a leaderboard
with a hole in it.

Keeping the gate for this site's own attributed shapes preserves the loud version where the
classifier can prove it is owed, which is better than the first draft of this ADR, and it is
still less than what it replaces: a parser bug that surfaces only as a bare figure mismatch
now ships, and the nightly sweep's finding is the only thing that says so. A future reader
deciding whether the sweep and the switch are still worth running should read this paragraph
as the answer. They are load-bearing now in a way they were not when the deploy gate caught
everything.

**Vocabulary changes.** CONTEXT.md's **Quarantine** and **Withheld line** both define
themselves by non-publication and stop describing what happens. The atom that replaces them
is a line's source, not its absence, and CONTEXT.md needs the entry when this is
implemented — noted here rather than pre-solved, in the way ADR-0005 left the **Provenance**
entry to #78.

**ADR-0005 survives with its tense changed and its boundary intact.** The explanation layer
explained why a number was missing; it now explains why a number is the league's rather than
ours. It still never changes a figure, and correction under #78 is still a separate
mechanism supplying a value neither record holds — which is now the only way a figure enters
this site from a human.

**Two games stop being open questions.** `dtksss0az7dpa97f` and `mksw641s8uwrx6vp` are
waiting on the league to republish plays it may never republish. Under this decision they
publish the league's figures immediately, keep their explanation, and stop being work.

**The nightly sweep gains a second kind of finding, and its wording must distinguish them.**
It reports on games past the watch window today. It now also reports an unattributed
disagreement, which is a different thing entirely — one says the provider has stopped
correcting a game, the other says this site may be misreading one. `scripts/reconciliation-check.sh`
sends one summary to one switch, so either the wording separates them or the person reading
the alert at 05:00 cannot tell which they have.

**Nothing about capture, the Archive or the reconciliation watch changes.** The derivation
still runs on every game and its output is still stored; this decides what happens to a line
it could not prove, and nothing upstream of that.
