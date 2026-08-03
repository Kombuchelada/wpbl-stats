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

### Provider quirks

Facts and edge cases about the Presto feed live in `docs/api-recon.md` § "Data quality
caveats" — the living registry. When you discover a new quirk of the upstream data,
record it there in the same pass as the code that handles it.
