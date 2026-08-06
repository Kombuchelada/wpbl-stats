# Family hues and self-hosted faces

## Status

Accepted — 2026-08-06. Amends the colour and type posture of
[ADR-0001](./0001-hand-authored-global-css-with-cascade-layers.md); everything else in
that decision stands.

## Context

ADR-0001 set the site's colour posture as a neutral ramp plus one accent, and its type as
the system font stack with a token left open for a later face. Both were founding-sprint
choices: the cheapest defensible position while the product was standings and box scores
with no identity of its own.

A design review in August 2026 rebuilt the identity deliberately. Three full candidate
stylesheet sets and four candidate palettes were built against the same markup, held to
the same test-enforced policies (colour discipline, cascade layers, WCAG AA in both
palettes), and flipped live behind a temporary dev-only switcher. Daniel chose the
editorial set — newspaper-scorecard register, Fraunces headlines, agate-dense tables —
carrying the fieldhouse palette, whose thesis is baseball's own field: grass-tinted
neutrals, turf-green accent, clay and sky as secondary hues.

The real decision inside that choice is what the secondary hues are *for*. A multi-hue
palette can decorate chrome, be applied freely, or carry meaning. Batting and pitching
are a permanent axis of this domain — two leaderboards, two kinds of season line, two
halves of every player page — and the site's differentiator is being a reference, which
argues for colour that helps a reader orient rather than colour that brands harder.

## Decision

**Colour**: the neutral ramp and single *interactive* accent remain, and two
meaning-bearing **family hues** join them — clay for batting, sky for pitching (CONTEXT.md,
"Family hue"). Family hues orient, never decorate: they may ink section rules, the rule
under a family table's header row, and tile labels. They never colour data cells. There is
still no free decorative colour, and still no team colours.

**Type**: two self-hosted faces replace the system stack — Inter as the workhorse for body
and stat tables, chosen for true tabular figures at agate sizes, and Fraunces for the
nameplate and headings. Latin-subset woff2 only, served same-origin (~90KB total, covered
by the existing one-origin test), licensed and credited in `wwwroot/fonts/OFL.txt`. No
build step was added: the files are vendored and `fonts.css` is hand-authored, so
ADR-0001's core holds.

The AA contrast gate widened rather than loosened: the family hues are tested against both
`--bg` and `--surface-alt` in both palettes, so every hue that can carry text clears 4.5:1
everywhere it lands.

## Consequences

Every future palette needs six accessible colours per scheme instead of four — the price
of meaning-bearing colour is a harder palette brief, and the contrast test enforces it
mechanically. Family coding must stay consistent as new surfaces appear (splits, a
fielding family one day would need its own hue deliberately, not by drift). The webfonts
put ~90KB on first visit that the system stack did not; subsetting and immutable caching
keep repeat visits free. The rejected candidate sets and palettes were deleted with their
switcher, but the policy tests still sweep `css/variants/` and `css/palettes/`
automatically, so the next churn inherits the same guardrails for the cost of dropping
files in place.
