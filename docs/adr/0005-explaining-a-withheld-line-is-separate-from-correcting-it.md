# Explaining a withheld line is separate from correcting it

## Status

Accepted — 2026-08-09.

## Context

Reconciliation withholds a derived line it cannot prove. Until now that was always
game-scoped — a game quarantined whole — and the site's only disclosure was a footer
count linking to `/quarantine`, which listed the raw comparison strings
(`Kelsie Whitmore (vjee…) pitching outs — derived 9, boxscore 6`). Once #80 withholds
lines per player, a season total can be short a game while the player, the team and the
leaderboard all still render, so the site needs to say *which* numbers are short and
*why* — the "why" being the part that has no representation anywhere today.

Two mechanisms could plausibly own that. One explains: it says a number is incomplete and
what caused it, and never changes the number. The other corrects: it supplies a value the
feed could not, which is what `/about` already promises and what #78 exists to back. They
look adjacent — both are humans writing something about a game the automated pipeline got
stuck on — and collapsing them is the obvious move. It is also the expensive one, because
they have different provenance: an explanation is editorial and carries no authority over
a stat, while a correction *is* a stat and has to be attributable, provenance-stamped and
reconcilable like any other.

The forcing detail is that causes cannot be classified automatically. Roughly half the
discrepancy shapes carry their cause — `Play-by-play name 'X' matches no rostered player`
is ours, `carries a stat line but no id` is the provider's — but every
`CompareBatting`/`ComparePitching` mismatch is structurally ambiguous, and that shape is
all twelve discrepancies on `qik38y6p8336rqzc`, the one game whose cause we actually know
in detail (caveat 24: a relief stint absent from the play-by-play). Automatic
classification renders "we have not established why" for precisely the case where we have.
So prose written by a person is unavoidable, which is exactly what makes the boundary
worth drawing before the first sentence of it is written.

> **2026-08-12: the motivating case dissolved, and the decision stands.** #89 found Peyton
> Coria's relief innings in the play-by-play after all, under Kelsie Whitmore's name,
> because the substitution row announcing her carried an empty narrative. `qik38y6p8336rqzc`
> reconciles, its curated note self-expired as this ADR said a note should, and the map is
> now empty. What that costs the argument above is its only worked example, not its
> premise: a bare `derived 9, boxscore 6` still carries no cause, so the day a game needs
> a person to say why, classification will still be unable to. The layering, the
> self-expiry and the explain/correct boundary are unaffected. What it does show is that a
> curated note is a claim about the data that can turn out to be wrong — this one asserted
> the plays were missing for five days — so a note is worth writing only after the
> derivable readings are exhausted, and is evidence of a parser gap until then.

## Decision

**Explaining a withheld line and correcting one are different mechanisms with different
provenance, and this repo keeps them apart.**

The explanation layer says why a number is short. It never changes a number, and no
surface it feeds may present a value that did not come from the derivation. A withheld
line stays withheld no matter how well it is explained.

Correction remains #78's: an operator-supplied value, provenance-stamped as such, that
publishes and reconciles like any other line. When one lands, the line stops being
withheld and the explanation for it disappears on its own, because nothing is short any
more.

**Implementation of the explaining half**: cause prose lives in a checked-in map from game
id to note, deployed with the code — versioned, reviewable in a PR, no runtime storage and
no admin surface on a read-only SSR site. It self-expires: a game that reconciles leaves
the quarantine list and takes its note with it. The trade-off accepted is that editing a
note requires a deploy. With three games in the list this is not a scaling decision, and
the alternative — a database column behind an authoring UI — would have built the storage
and authentication shape of a correction mechanism for something that is not one, which is
the confusion this ADR exists to prevent.

## Consequences

A future reader will find editorial prose about data in the source tree and should read
this before moving it into the database; the move is fine, the merge with #78 is not.

The site will eventually hold three kinds of line — derived and proven, withheld, and
hand-corrected — and only the first two exist now. The vocabulary is named so the third
can arrive without renaming anything: `WithheldLines` describes what it holds, and a
corrected line is simply no longer withheld. `CONTEXT.md`'s **Provenance** entry has no
room for an operator-supplied value yet and will need extending when #78 lands; that is
noted here rather than pre-solved, because #78 has not settled its shape.

`/about` currently promises hand correction and nothing implements it. This decision does
not discharge that promise — it narrows what the promise is *for*, since a reader who
finds a short total now gets told why, rather than being left to infer that the site is
simply wrong.
