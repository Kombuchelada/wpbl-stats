# Styling

The CSS rules for this repo. The reasoning behind them — and the alternatives that were
rejected — is in [ADR-0001](../adr/0001-hand-authored-global-css-with-cascade-layers.md).
This document is the living rulebook; the ADR is frozen history. Don't restate the argument
here, and don't edit the ADR when a rule changes.

Most of these rules are also enforced as tests (see [Enforcement](#enforcement)). If you
find yourself wanting to suppress one, that's a design conversation, not a test fix.

## No build step

CSS is hand-authored and shipped as-is. There is no Node toolchain, no Tailwind, no
Sass/PostCSS, no stylelint — and adding one is an ADR-level decision, not a convenience.

Fingerprinting, brotli/gzip precompression, and immutable cache headers are handled by
`MapStaticAssets()`. Reference stylesheets through `/@Assets["..."]` so they get that
treatment. The leading slash is load-bearing and belongs *outside* the lookup: crawlers
that ignore `<base href="/">` resolve a relative URL against the current directory, so
`/leaders/batting` fetches `/leaders/css/…` and 404s (#58), while moving the slash inside
— `@Assets["/css/base.css"]` — misses the manifest and quietly returns the key with no
fingerprint. Both shapes are pinned by a test in `SeoTests`.

The only vendored CSS is the reset. It is owned in-repo, credited in a comment, and not
updated from upstream.

## File layout and cascade layers

```
src/WpblStats.Web/wwwroot/css/
├── tokens.css       — custom properties only. Nothing else. Ever.
├── fonts.css        — @font-face for the two self-hosted faces. Nothing else.
├── reset.css        — the vendored reset
├── base.css         — bare element styles: headings, links, table, dl, details
├── layout.css       — page frame: header, nav, main, footer, container widths
├── components.css   — named patterns: stat table scroll region, leaders strip
└── utilities.css    — the closed utility set
```

Each file is `<link>`ed separately. `tokens.css` loads first and opens with the single
declaration that establishes cascade order for all of them:

```css
@layer reset, tokens, base, layout, components, utilities;
```

Every rule in every file sits inside a `@layer` block. **A later layer always wins,
regardless of selector specificity** — which is the whole point. If you are counting
specificity or reaching for `!important`, the rule is in the wrong layer.

Blazor CSS isolation is not used. The one exception is `MainLayout.razor.css`, which holds
`#blazor-error-ui` and nothing else. Don't add `.razor.css` files.

## The two scripts

Two hand-authored scripts ship, and this is a closed set. Each is pure enhancement: the
page is complete and correct without it, it is deferred so nothing waits for it, and there
is no way to express it in CSS. Anything proposed as a third wants all three of those —
ADR-0001 rejected a theme toggle for failing the first.

- `wwwroot/js/hotlinked.js` — a player portrait (#33) and a club's mark (#74) are
  hotlinked from the league's CDN, and a failed `<img>` is the one state CSS cannot reach:
  the broken-image chrome is the browser's, drawn inside our own reserved square. It swaps
  that image for the empty-state tile the server already renders for a player with no
  portrait or a club with no logo. Both tiles take their text from the image's own `alt`,
  which is why a hotlinked image carries one even where it is `aria-hidden`.
- `wwwroot/js/localtime.js` — game times are rendered as UTC because output caching keys on
  the data version, so one rendering serves every visitor and the render cannot know a
  timezone (#63). The server ships the instant in `<time datetime>` via the `GameTime`
  component; the script restates it in the visitor's zone, in the same format so the column
  keeps its width.

A script that mutates rendered text must re-run on Blazor's `enhancedload` event: enhanced
navigation diffs the new markup against the live DOM and puts the server's text back.

## `class` is for styling, `data-*` is for tests

**No CSS selector may reference a `data-*` attribute. No test may assert on a `class`.**

The `data-*` attributes in the markup are test hooks, regexed by
`tests/WpblStats.Tests/Harness/HtmlAssert.cs`. They and the stylesheet need to change
independently. Style off one and renaming a test hook silently breaks the design, while
adding a test hook silently restyles a page.

The **one documented exception** is `CssPolicyTests.EveryClassInTheMarkup_IsSelectedByAStylesheet`,
which reads classes out of the rendered markup. It asserts nothing about content — it is
this rule's own enforcement, and it has to see both sides to check they still meet. Any
other test that mentions a class is the thing this rule forbids.

## Element-first

**Style bare semantic elements by default. Add a class only for deliberate deviation.**

Every table on this site is a stat table, so `main table` should simply look right with no
class at all. A page added later that renders a plain `<table>` inherits the house style
automatically — forgetting to style something becomes impossible rather than merely
unlikely. This is the main mechanism holding the site consistent; preserve it.

The corollary: base element styles must stay restrained enough that a genuinely
non-tabular table can opt out cheaply.

When you do need a class, use a flat, short, descriptive one — `.leaders-strip`,
`.numeric`. Not BEM. Cascade layers plus a single global stylesheet make collision-proofing
unnecessary.

## Tokens

Two tiers. Primitives describe *what a value is*; semantic roles describe *what it's for*.
Components consume roles only.

```css
--gray-700: #3f3f46;            /* primitive */
--text-muted: var(--gray-700);  /* semantic role — this is what rules use */
```

**No raw colour value — hex, `rgb()`, `hsl()`, named colour — appears outside
`tokens.css`.** This is what makes a theme change one edit in one file instead of a hunt
through six. It is enforced by test.

- **Spacing** — 4px-anchored rem scale, t-shirt names (`--space-3xs` … `--space-xl`). Don't
  invent intermediate steps; adjust the scale or use an existing step.
- **Type** — fluid `clamp()` for headings. **Fixed sizes for tabular data.** Density is the
  design in a stat table; fluid type applied to table text is an active mistake.
- **Measure** — how wide prose-shaped content may get, in `ch` so it tracks the font the
  rule lands on. Single-tier and named for what it constrains: `--measure-prose` (65ch, one
  column of running sentences) and `--measure-pairs` (60ch, the `<dl>` grid, where the cap
  bounds a term-and-description pair across two columns rather than a line — tighter on
  purpose). **No bare `ch` value outside `tokens.css`**; a third measure means a third role,
  not a literal.
- **Faces** — two, both self-hosted latin-subset woff2 under `wwwroot/fonts/` (credited and
  licensed in `OFL.txt` there): Inter is the workhorse for body *and* stat tables — chosen
  for true tabular figures — and Fraunces carries the nameplate and headings. No font may
  arrive from another origin (SeoTests' one-origin rule). Swapping a face is a
  `--font-sans`/`--font-display` edit plus a `fonts.css` block, never a rule change.
- Stat cells carry `font-variant-numeric: tabular-nums` so digits align down a column.

## Responsive

Mobile-first, in the literal sense: **base styles are phone styles and are not wrapped in a
media query.** If a rule needs a query to apply on a phone, the base is wrong.

- **`min-width` only.** Never `max-width`, never a range. One direction means the cascade
  reads top-to-bottom as small → large.
- **`em` units** in query conditions, so the layout responds to a raised default font size.
- **Two breakpoints, and this is a closed set.** Adding a third is a deliberate act:
  update this list, and update the enforcing test.

  | Name | Value | Roughly |
  |------|-------|---------|
  | `md` | `40em` | 640px |
  | `lg` | `64em` | 1024px |

  Custom properties are invalid inside media query conditions, so these values are
  repeated literally. That is a platform limitation, not an oversight — this table is the
  single source of truth.
- **Prefer intrinsic sizing to queries.** `clamp()` for container width, `auto-fit`/
  `minmax()` for grids. Most of this site's layout should need no query at all.
- No container queries. The pages are one column at every size; revisit if that changes.
- The container is **wide** — a nineteen-column leaderboard wants the screen. Constrain
  only genuinely prose-shaped content (footer disclaimer, legend definitions) to a readable
  measure, at the element level.

## Tables

Wide tables scroll horizontally with a sticky identity column. **Nothing is hidden at any
viewport** — that would contradict the project's *reference depth over recency* rule.

Use the shared `StatTable` component rather than a bare `<table>`. `overflow-x` on a
`<table>` requires `display: block`, which detaches the table layout algorithm and
de-aligns the columns, so the wrapper is structural rather than cosmetic.

The wrapper must carry `role="region"`, an accessible label, and `tabindex="0"`. Without
them the scrolled-off columns cannot be reached by keyboard at all. This is not polish.

The sticky column needs an opaque background from a token — not `transparent`, or rows
scroll visibly beneath it — and a right-hand border so it reads as a seam.

**A cell ends where its column ends.** Cells are aligned to the end by default, because a
stat column is read downwards: right-aligned digits put units under units, and a
three-figure total is visibly longer than a two-figure one. Two things opt out.

- The **identity column** — a name or a date — and the header above it. Both are selected
  off the table's own structure (`tbody th`, and `thead th:first-child` only in a table
  that `:has(tbody th)`), so they need nothing in the markup. A one-row season summary has
  no row header, and its first column is a statistic like every other, so it correctly
  keeps the figures' alignment.
- A **column of prose** — an opponent, a venue, a status, a fielding position, the team on
  a leaderboard. It carries `.text` on its header cell and on every cell under it. A
  **score** counts as one: `3–1` is a pair rather than a magnitude to compare down the
  column, and it reads beside the team that scored first.

`.numeric` is the same class in the other direction, for the rare table whose first column
is a figure while a later one is the identity — the roster, where the uniform number leads.
Reach for it only there; a cell that is simply a number needs no class at all.

**Every header cell carries `scope="col"`, and a row's identity cell is
`<th scope="row">`.** The browser's own heuristics cover a small table; they thin out on a
nineteen-column board where a figure is meaningless without both its column and its player.
A row header inherits body weight (`tbody th` in `base.css`) so this is audible and not
visible — do not let it bold a column of names. Tables with no identity column — a
one-row season summary, where every cell is a statistic — correctly have no row header.

### Saying what a table is short

A caveat about a table is attached with **`aria-describedby` on the `<table>`, pointing at
the note's `id`** — not by proximity, and deliberately not by `<caption>`.

`<caption>` is the element for this and is the first thing reached for. It does not work
here: a caption is laid out at the table's width, so inside the scroll region a wide board
pushes its own caveat off-screen. The note lives outside the scroller, wrapping at a
readable measure, and the association carries the meaning that the DOM order otherwise
loses — a description is announced on entering the table, rather than after every figure
it qualifies.

Two rules on the marks themselves:

- **No `title` attribute for anything a reader needs, and there is no exception.** It does
  not exist on a touch device, it is not reachable by keyboard, and screen readers announce
  it only at raised verbosity. Anything said only in a `title` is said to nobody. Put it in
  `.visually-hidden` text instead — or, where the expansion would be read back dozens of
  times in a row, in a legend. `<abbr>` held the last carve-out and no longer does: the
  play list's pitch codes are bare `<abbr>` elements defined once in `PitchLegend` (#84).
- **A repeated marker names its own subject.** Screen readers offer a list of every link on
  the page, read out of context, where forty identical `short 1 game` entries name nothing.
  The visible text stays terse; the subject goes in `.visually-hidden`.

### A link into another page's fragment must opt out of enhanced navigation

`<a href="/quarantine#qik38y6p8336rqzc">` **does not work** under Blazor's enhanced
navigation. The click is intercepted, the address bar updates, and the target is then
fetched in a loop and never rendered — measured in a real browser as a hundred requests for
`/quarantine` in two and a half seconds with the old page still on screen. A long-press
"open in new tab" works normally, which is what makes it read as a styling bug rather than
a navigation one.

Any link whose href carries a fragment for a *different* page needs:

```razor
<a href="@Display.QuarantineHref(Games)" data-enhance-nav="false">
```

The browser then navigates normally and scrolls to the section, which is the whole point of
the deep link. A fragment on the *current* page is fine and needs nothing.

`data-enhance-nav` is **Blazor's own attribute, and the documented exception** to
`data-*` being for tests. It is the only one; anything else in `data-*` is a test hook.
`LinkPolicyTests` enforces the rule against `Display.QuarantineHref`, which is where every
one of these links is built.

**A caveat is never a `<details>`.** It is the tidy-looking change someone proposes every
time, and it is backwards: collapsing a caveat behind a click hides exactly the thing the
reader needed unprompted, and it contradicts *nothing is hidden at any viewport* above.
`<details>` is right for evidence *under* an explanation — `/quarantine`'s raw discrepancy
strings, `StatLegend`, `PitchLegend`, `SnapshotProvenance` — and wrong for the claim itself.

A legend goes **after** the tables it explains and **before** a play list: a table names its
columns in its own header row, so its legend is a footnote, while a pitch code is met cold
partway down a hundred plays and a definition further down still is found only by someone
who already knew to look.

## Themes

Both palettes ship, selected by `prefers-color-scheme`. There is no toggle.

Set `color-scheme: light dark` so the browser adapts scrollbars, form controls, and the
default canvas — this notably includes the scrollbar on the table wrapper, which looks
wrong in dark mode without it.

Dark mode is a block that reassigns **semantic roles only**. Primitives don't move and
component rules don't change. If a theme change requires editing anything outside
`tokens.css`, a raw value has leaked.

Colour is a neutral ramp, one interactive accent used sparingly — links, focus rings,
league-leader emphasis — and the two **family hues**: clay for batting, sky for pitching
(CONTEXT.md, "Family hue"; ADR-0004 records the amendment from the original one-accent
posture). Family hues orient, never decorate: they land on section rules, the rule under a
family table's header, and tile labels — and **never on data cells**, which stay neutral.

Team colour appears in **exactly one place**: the plate behind a club's mark on the game
page's scoreboard, whose disc takes the club's league-published primary. The hex is
**data off the team record** (`wpbl_team`, api-recon caveat 35) — rendered as an inline
`--team-plate` custom property per mark by `Display.TeamPlate`, never a stylesheet value,
falling back to `--crest-bg` for a club with no colour on record. Every primary the league
publishes is dark, which is what lets its two white-ink marks read in both palettes; the
contrast obligation stays the plate's, not ours. Beyond that plate, no team colour
anywhere: not on data cells, rules, or text. (ADR-0004's original premise — that the
*stats feed* carries no colours, so team colour would be curated data — was half right:
the feed carries none, but the league's own records publish them, which is why this is
data-driven rather than curated.)

The **one thing on the site that does not follow the theme** is the plate a club's mark
sits on (#74): `--crest-bg`, or on the scoreboard the club's own published primary via
`--team-plate` above. It is dark in both palettes and is therefore not reassigned in
the dark block — two of the four logos the league publishes are white on transparent, and
every light backing shows them as an empty square (api-recon caveat 35). It is a plate for
someone else's artwork rather than a surface of ours, in their colour where they publish
one and one shared neutral where they don't.

## Utilities

The utilities layer is a **closed set**. Adding to it is a deliberate act — extend this
list in the same commit. Utilities are where hand-authored CSS quietly becomes
unmaintainable, because each new one is individually justifiable.

| Utility | Purpose |
|---------|---------|
| `.visually-hidden` | Available to screen readers, removed from visual flow |

## Enforcement

The rules above are implemented as tests over the CSS source, in the existing xUnit suite.
They check that:

- no colour literal appears outside `tokens.css`
- no bare `ch` measure appears outside `tokens.css`
- no selector references a `data-*` attribute
- every `class` in the rendered markup is selected by some stylesheet — a class nothing
  styles reads as a design hook a later change can rely on, and it cannot
- no rule uses `!important`
- every `@media` condition uses `min-width`, `em` units, and one of the two documented
  breakpoint values — preference queries (`prefers-color-scheme: dark`,
  `prefers-reduced-motion: reduce`) are the two allowed exceptions, since they are the
  system's own theming and motion mechanisms
- only declared layer names appear in `@layer` blocks
- documented foreground/background token pairs clear WCAG AA (4.5:1) — **in both
  palettes**. The documented pairs (mirrored in `CssPolicyTests.ContrastPairs` and
  `FamilyContrastPairs`; extend doc and test together): `--text`/`--bg`,
  `--text-muted`/`--bg`, `--link`/`--bg`, `--accent`/`--bg`, `--text`/`--surface`,
  `--text`/`--surface-alt`, `--text-muted`/`--surface-alt`,
  `--danger-text`/`--danger-bg`, `--crest-text`/`--crest-bg`,
  `--batting-accent`/`--bg`, `--pitching-accent`/`--bg`,
  `--batting-accent`/`--surface-alt`, `--pitching-accent`/`--surface-alt`
- during a design churn, candidate stylesheet sets under `css/variants/` and candidate
  palettes under `css/palettes/` are swept by the same suite automatically while they
  exist, so promoting a winner is a file move, not a rework

There is no visual regression testing. The substitute is `/styleguide`, a page rendering
every pattern at once — tables, sticky column, legend, nav, footer, the full type scale.
It ships with `noindex`, and stays out of `/sitemap.xml` — that sitemap is built from an
explicit URL list, so it excludes the page by default, the same way `/quarantine` is
excluded. When you add or change a pattern, add it there; drift that tests cannot see
becomes visible on that page or nowhere.
