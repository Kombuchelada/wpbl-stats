# The box score decides whose plate appearance it was

## Status

Accepted — 2026-08-31.

## Context

Two archived games do not reconcile because the feed's play-by-play names the wrong batter.
After a substitution its `batter_name` **and** its narrative go on naming the player who
left the lineup spot, while the league's official box score credits the one who came in:

- `swof9w8fb4z5n6yz` seq 106 — `Ela Day-Bédard struck out swinging`, after
  `Liz Gilder to p for Ela Day-Bédard.` at seq 78. One at-bat and one strikeout.
- `zpp9h33tj77csmoq` seq 99 — `Amira Hondras singled to left field`, after
  `Mo'ne Davis to cf for Amira Hondras.` at seq 52. One at-bat, one hit and the run it
  became.

Both are net-neutral swaps between two players, and in both the derivation is wrong in
exactly the way the box score says. Nothing else in either game disagrees.

Three ways to settle it were considered (issue #161).

**Track the lineup.** Model each team's batting order from the substitution rows and credit
the spot's current occupant. It is the version that keeps the play-by-play as the sole
source, and it nearly works: read every move in `zpp9h33tj77csmoq` — including Hondras
taking Villareal's spot at seq 59 and Davis taking hers back at seq 92 — and the rows do
land on the box score's answer. But the game carries fourteen roster-move rows touching
four players, two of them the malformed `/  for <Name>.` form with the subject dropped
(caveat 1), so occupancy is never provably complete. Stop at the first move and two of
Hondras's own strikeouts land on Davis, breaking figures that reconcile today. And the
model would re-attribute every game in the Archive, not these two.

**Exempt both**, the way caveat 41's empty plays and caveat 46's corrupted clause are
exempted. Cheapest and safest, but it withholds two games we can read, and it blames the
feed for something its own box score settles.

**Let the official line decide.** The feed's play-by-play is regularly wrong about the
name; its box score is the league's own word on the same question, published in the same
payload. The one thing we do not derive is the name.

## Decision

**Where a team's derived batting disagrees with the official box score by exactly a swap
between two players the play-by-play links by a substitution, the box score decides whose
plate appearance it was.**

The rule moves figures between two lines and changes no figure: every event is still
derived from the narrative, and the team's total is untouched. It fires only when

- the team's batting disagreements are exactly two players', one over by precisely what the
  other is under, in every category reconciliation compares;
- there is no residue of any kind; and
- a substitution row of this game's own play-by-play names them both.

Anything else and it does nothing, and the game stays quarantined. Those conditions are the
decision, not an implementation detail: without the last one the rule would reconcile any
two-player disagreement on the box score's say-so, including one this site caused by
misreading a name — which is the failure it most resembles and the one that must stay
loud.

**Every game it fires on says so on its own page**, in a sentence naming both players, the
figures moved and the substitution row that licensed it.

## Consequences

**Reconciliation stops being fully independent for these games, and that is the cost.** The
gate's whole value is that two records built from different data are compared; here one of
them supplies an input to the other. The narrowness above is what bounds the damage — a
swap and nothing else, on a pair the narrative itself links — but the honest statement is
that a game reconciling through this rule has been proved less than a game that reconciles
without it. The disclosure exists so that a reader is never told otherwise.

**This is neither of ADR-0005's two mechanisms, and it does not reopen them.** That decision
separates *explaining* a withheld line from *correcting* one, and both are about a number.
This is about a name: no value is supplied by an operator or by us, no figure changes, and
nothing is withheld once it fires. A correction under #78 would still be a correction.

**It will fire on games nobody has looked at.** The conditions are checked per game at
ingest, so a future game with the same defect reconciles and discloses without a code
change — which is the point, and also why the disclosure is a rendered surface rather than
a note in a commit message.

**If the feed stops doing this, nothing has to be removed.** A game whose play-by-play names
the right batter has no delta, so the rule is silent, exactly as it is on every game in the
Archive but these two.
