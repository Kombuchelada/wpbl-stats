#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# player-id-audit: list every player id with games that no league directory
# record names, directly or through the alias table — and every team id the
# same way, against the league's team records and the team alias table
#
# WHY THIS EXISTS
#   The provider mints a new player id per team change and for the postseason,
#   and the league's directory names one (docs/api-recon.md caveat 53). Every id
#   left over renders the feed's spelling of her name and no biography until a
#   person adds it to src/WpblStats.Core/Curation/player-id-aliases.json. This is
#   how they find it: run it after a new season, a trade, or a postseason.
#
#   A club gets a new team id for the postseason too, under a season of its own,
#   and the league's team record names only the regular season's (caveat 55).
#   Every team id left over is a club whose postseason rows carry no crest and
#   have a page of their own, until it goes in
#   src/WpblStats.Core/Curation/team-id-aliases.json.
#
# IT ONLY SUGGESTS
#   The candidates it prints are a name match, for a person to check against the
#   teams and dates beside them. The site itself never matches on names, and the
#   table is never written by a tool.
#
# USAGE (Homelab, from anywhere in the checkout)
#   ./scripts/player-id-audit.sh                            # ./archive, newest applied capture
#   ./scripts/player-id-audit.sh --archive /path/to/archive
#   ./scripts/player-id-audit.sh --directory <page-1.json> <page-2.json>
#   ./scripts/player-id-audit.sh --aliases <table.json> --show-aliases
#   ./scripts/player-id-audit.sh --teams <page-1.json> --team-aliases <table.json>
#
#   By default it reads the newest directory and team captures ingest would
#   actually apply, skipping newer ones in the unformatted shape (caveat 54), and
#   says which.
#
#   Exit 0: every player and team id is reached. Exit 1: an unaliased id or a
#   problem in either table, each printed, and nothing else. Exit 2: it could not
#   run — no archive or capture, a capture ingest would not apply, an unreadable
#   alias table, bad arguments. Reads every boxscore snapshot and, for the team
#   ids, every games-index capture in the Archive (the schedule is where a team
#   row is made, so it can carry an id before any box score does): about 40
#   seconds on devbox, and longer on Homelab's disk.
# ---------------------------------------------------------------------------
set -euo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# -I: the Archive is the provider's bytes, and nothing beside them gets imported.
exec python3 -I "$repo/tools/player-id-audit.py" "$@"
