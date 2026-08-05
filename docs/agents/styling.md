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
`MapStaticAssets()`. Reference stylesheets through `@Assets["..."]` so they get that
treatment.

The only vendored CSS is the reset. It is owned in-repo, credited in a comment, and not
updated from upstream.

## File layout and cascade layers

```
src/WpblStats.Web/wwwroot/css/
├── tokens.css       — custom properties only. Nothing else. Ever.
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

## The one script

`wwwroot/js/portrait.js` is the only hand-authored script on the site. It exists because a
player portrait is hotlinked from the league's CDN (#33) and a failed `<img>` is the one
state CSS cannot reach — the broken-image chrome is the browser's, drawn inside our own
reserved square — so it swaps that image for the empty-state tile the server already
renders for a player with no portrait.

Treat this as a closed set too. A second script wants the same justification: the page must
be complete and correct without it, it must not block rendering, and there must be no way
to express it in CSS. ADR-0001 rejected a theme toggle for failing the second of those.

## `class` is for styling, `data-*` is for tests

**No CSS selector may reference a `data-*` attribute. No test may assert on a `class`.**

The `data-*` attributes in the markup are test hooks, regexed by
`tests/WpblStats.Tests/Harness/HtmlAssert.cs`. They and the stylesheet need to change
independently. Style off one and renaming a test hook silently breaks the design, while
adding a test hook silently restyles a page.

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

## Themes

Both palettes ship, selected by `prefers-color-scheme`. There is no toggle.

Set `color-scheme: light dark` so the browser adapts scrollbars, form controls, and the
default canvas — this notably includes the scrollbar on the table wrapper, which looks
wrong in dark mode without it.

Dark mode is a block that reassigns **semantic roles only**. Primitives don't move and
component rules don't change. If a theme change requires editing anything outside
`tokens.css`, a raw value has leaked.

Colour is a neutral ramp plus one accent, used sparingly — links, focus rings, league-leader
emphasis. No team colours: the feed carries none (`color` is an empty string, see
`docs/api-recon.md`), so they would be curated data with eight contrast pairs to maintain.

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
- no selector references a `data-*` attribute
- no rule uses `!important`
- every `@media` condition uses `min-width`, `em` units, and one of the two documented
  breakpoint values — preference queries (`prefers-color-scheme: dark`,
  `prefers-reduced-motion: reduce`) are the two allowed exceptions, since they are the
  system's own theming and motion mechanisms
- only declared layer names appear in `@layer` blocks
- documented foreground/background token pairs clear WCAG AA (4.5:1) — **in both
  palettes**. The documented pairs (mirrored in `CssPolicyTests.ContrastPairs`; extend
  both together): `--text`/`--bg`, `--text-muted`/`--bg`, `--link`/`--bg`,
  `--accent`/`--bg`, `--text`/`--surface`, `--text`/`--surface-alt`,
  `--text-muted`/`--surface-alt`, `--danger-text`/`--danger-bg`

There is no visual regression testing. The substitute is `/styleguide`, a page rendering
every pattern at once — tables, sticky column, legend, nav, footer, the full type scale.
It ships with `noindex`, and stays out of `/sitemap.xml` — that sitemap is built from an
explicit URL list, so it excludes the page by default, the same way `/quarantine` is
excluded. When you add or change a pattern, add it there; drift that tests cannot see
becomes visible on that page or nowhere.
