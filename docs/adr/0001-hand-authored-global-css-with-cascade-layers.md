# Hand-authored global CSS with cascade layers

## Status

Accepted — 2026-08-03

## Context

The site is a Blazor Web App rendered as static SSR. Its markup is genuinely semantic —
`<table>`, `<thead>`, `<dl>`, `<details>` — and carries almost no class attributes. Until
this decision it shipped the untouched Blazor template stylesheet, whose rules referenced a
Bootstrap that was never loaded, so every page rendered as browser defaults.

We needed styling that is fast, mobile-first, maintainable by a single author, and above
all *consistent*: the same dense stat table appears on six pages (batting leaders, pitching
leaders, standings, box scores, team rosters, player game logs), and those six must not
drift apart.

Two existing properties of the codebase shaped the choice. `MapStaticAssets()` is already
enabled, so fingerprinting, brotli/gzip precompression, and immutable cache headers happen
without a bundler. And ~30 `data-*` attributes exist purely as test hooks, asserted by
regex in `HtmlAssert.cs`.

## Decision

**No build step.** CSS is hand-authored and shipped as-is. No Node, no Tailwind, no
Sass/PostCSS, no stylelint.

**No runtime dependencies**, with one exception: a vendored ~30-line reset, owned in-repo
and credited in a comment.

**Global-first, organised by cascade layers.** Six files under `wwwroot/css/`, ordered by a
single `@layer reset, tokens, base, layout, components, utilities;` declaration. Blazor CSS
isolation is retained only for `MainLayout.razor.css` (`#blazor-error-ui`).

**Element-first.** Bare semantic elements carry the house style; a class marks only
deliberate deviation.

**`class` is for styling, `data-*` is for tests.** Neither may be used for the other's
purpose, in either direction.

**Two-tier design tokens.** Primitives feed named semantic roles; components consume only
roles. No raw colour value appears outside `tokens.css`.

The day-to-day rules that follow from this — layer order, token naming, the closed
breakpoint and utility lists — live in `docs/agents/styling.md`, which changes over time.
This ADR does not.

## Considered options

**Tailwind (standalone binary or via Node).** Rejected. Tailwind's payoff curve is about
team coordination and component churn; this is one author writing static semantic tables.
Adopting it would also mean either a Node toolchain in a Docker build that is currently two
`dotnet publish` lines, or a vendored binary in the build stage — real cost against a
benefit that doesn't apply at this scale.

**Sass or PostCSS.** Rejected. The three historical reasons to compile CSS — nesting,
variables, and cascade control — are now baseline platform features. Bundling and hashing,
the other reason, is already handled by `MapStaticAssets()`.

**A classless library (Pico.css) or a token library (Open Props).** Rejected. The stat
table *is* this site's visual identity — row density, numeric alignment, column rhythm — and
generic libraries are tuned for airy four-column marketing tables. We would have overridden
essentially all of it while shipping 20–30 KB gzipped to style six elements we'd restyle
anyway.

**Blazor CSS isolation throughout.** Rejected, and this is the most surprising rejection
for a .NET reader, so it is the one most worth recording. Isolation solves collisions
between independently-authored components; our problem is the opposite. Six pages render
the *same* table, and per-component stylesheets would let their row padding diverge cheaply
and invisibly — the precise failure mode we are trying to prevent. Two mechanical problems
reinforce it: scoped styles don't cross component boundaries without `::deep` (and
`StatLegend`/`TeamLink` appear on most pages), and the generated `[b-hash]` attribute
outranks equivalent global selectors, making a mixed model fiddly to override.

**Column-priority hiding on mobile**, instead of a horizontally scrolling table with a
sticky identity column. Rejected as a direct conflict with the project's *reference depth
over recency* rule: a reference site whose OBP column disappears on the device most people
browse from is not a reference site.

**A user-facing theme toggle**, instead of `prefers-color-scheme` alone. Rejected. Under
SSR a toggle requires a render-blocking inline script in `<head>` to avoid a white flash on
every navigation — a script on the critical path of a site whose pitch is that it is fast,
to express a preference the OS already knows. The token architecture leaves the door open:
adding one later is a `[data-theme]` selector alongside the media query.

## Consequences

**The policies need mechanical enforcement**, because declining Node also declined
stylelint. They are implemented instead as xUnit tests over the CSS source — no hex outside
`tokens.css`, no `data-` in selectors, no `!important`, media-query shape, declared layer
names — plus a WCAG AA contrast check across documented token pairs in both palettes. These
tests are the enforceable copy of the rules; the docs are the explanation.

**Breakpoints cannot be tokens.** Custom properties are invalid inside media query
conditions, so the two breakpoint values are repeated literally and documented in one
comment block. This is a platform limitation with no build-step-free workaround.

**Horizontally scrolling tables need a wrapper element.** `overflow-x` on a `<table>`
requires `display: block`, which detaches the table layout algorithm and de-aligns columns.
A shared `StatTable` component provides the wrapper, which slightly qualifies the
element-first principle: pages use that component rather than a bare `<table>`. The scroll
container also needs `role="region"`, a label, and `tabindex="0"`, without which the
scrolled-off columns are unreachable by keyboard.

**Base element styles must stay restrained.** Because element-first styles every `<table>`,
a genuinely non-tabular table later — a two-column metadata block, say — arrives dressed as
a dense stat grid and must opt out. Opting out has to remain cheap.

**Team colour is deferred, not foreclosed.** The upstream feed carries none (`color` is an
empty string; see `docs/api-recon.md`), so a team palette would be hand-curated data with
eight contrast pairs to maintain across two themes. If it lands later it enters as
page-scoped semantic token overrides, which the two-tier architecture already supports.
