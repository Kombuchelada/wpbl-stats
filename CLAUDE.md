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

### CI is local

Nothing runs on GitHub; the gate is local scripts and a commit status (ADR-0013,
`deploy/README.md` § "The gate"). Run `scripts/setup-hooks.sh` once per clone (it turns on
the pre-push hook that guards `main`). Run `scripts/check.sh` on your committed branch
before opening a PR: it posts `local/check` on the commit, and only a run on Homelab
includes the archive gate. Merge with `scripts/merge.sh <pr>...`, never `gh pr merge` or
`git push --no-verify`, which bypass the gate. The hook lives in the clone's own
`.git/hooks`, not `core.hooksPath`: Claude Code rewrites that path whenever it makes an agent
worktree, which once switched the gate off silently. A checkout from before #243 has no
tracked hook, so it refuses pushes to `main`; land those with `merge.sh`. Ship
with `scripts/ship.sh` (`--capture` for capture, between games only).

### Hosting it

**Any session that changes what the site renders ends with the site online.** Don't ask
first and don't wait to be told — run `./scripts/dev-site.sh up` as part of finishing the
work, and put the tailnet URL it prints in the closing report. The point of the work is
looking at it, usually from another device, and being asked "shall I?" every time is the
friction the script was written to remove (issue #90).

"Changes what the site renders" is the test: pages, components, CSS, rendering, ingest,
the data model. Not CI, deploy scripts, docs, or terraform — those end with the stack
however they found it.

The site is then deliberately left running, which is the one exception to `land`'s sweep
of running infrastructure. See `.claude/skills/host/SKILL.md` for the rest, including the
`save` step that keeps the next stand-up at 40 seconds.

### Unattended windows

`scripts/overnight-loop.sh` runs a fixed wall-clock window of work with no one
watching — one headless `claude -p` per unit, serially, onto one branch, riding out
usage limits. The brief that decides *what* to work on is a file in
`scripts/overnight/`, picked with `MODE`. See `.claude/skills/overnight/SKILL.md`
before starting or changing one; it carries the traps, including the two that cost
real damage (never edit the script while it runs, never add `git clean`).

### Provider quirks

Facts and edge cases about the Presto feed live in `docs/api-recon.md` § "Data quality
caveats" — the living registry. When you discover a new quirk of the upstream data,
record it there in the same pass as the code that handles it.

One exception, and only one: a **quarantine investigation session** launched by
`scripts/quarantine-watch.sh` cannot write to this checkout at all (its allowlist is in
`deploy/claude/quarantine-investigation.settings.json`, and the reasons are in
`deploy/MONITORING.md`). It ships no code either, so there is no "same pass" to be in — it
quotes the paragraph in the issue it files, and whoever picks that up lands it here.
