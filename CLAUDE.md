# wpbl-stats

## Agent skills

### Issue tracker

Issues live as GitHub issues in `Kombuchelada/wpbl-stats`, managed via the `gh` CLI. See `docs/agents/issue-tracker.md`.

### Triage labels

The five canonical triage roles, each using its default label string. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context — `CONTEXT.md` and `docs/adr/` at the repo root. See `docs/agents/domain.md`.

### Styling

Hand-authored global CSS, no build step. Cascade layers, two-tier tokens, element-first,
and a hard `class`-for-styling / `data-*`-for-tests separation. See `docs/agents/styling.md`
before touching any CSS or adding markup hooks.

### Site media

Pixel art source lives in `media/`, generated with Pixellab; nothing there is served. The
favicon files in `src/WpblStats.Web/wwwroot/` are **generated from it, not hand-authored** —
edit the source and rerun `media/tools/build_favicon.py` rather than touching them. See
`media/README.md` before generating any new art: it carries the content rules (women
players, no logos or cap monograms, check the mix across the whole set) and the settings
and dead ends that cost generations to find.

### Provider quirks

Facts and edge cases about the Presto feed live in `docs/api-recon.md` § "Data quality
caveats" — the living registry. When you discover a new quirk of the upstream data,
record it there in the same pass as the code that handles it.
