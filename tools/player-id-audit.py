#!/usr/bin/env python3
"""Which player ids have games but no league directory record to name them.

The provider mints a new Presto player id for a woman when she changes team and
again for the postseason, and the league's `wpbl_player` directory names only one
of them in `stats_player_id` (docs/api-recon.md caveat 53). The site joins the
directory on that id and on nothing else, so every other id of hers renders the
feed's spelling of her name and none of her biography — unless the hand-curated
alias table, `src/WpblStats.Core/Curation/player-id-aliases.json`, links it to her
record.

This lists every player id the archived boxscores carry that is neither named by
a directory record nor aliased to one, with the names the feed gave it, the teams
and dates it played under, and the directory records whose names come closest.
It exits nonzero when there is any, so it can gate. **It only suggests**: the
name match here is a hint for the person curating the table, and the site itself
never matches on names ("join on the ids, never the names").

It also checks the table against the directory it is given, which can change
under it:

  * an alias whose target record is gone (a slug renamed, an id re-pointed) — the
    ids behind it are back to rendering the feed's name;
  * an alias for an id some record now names itself — the directory wins over the
    alias at ingest, so the alias is dead and should go;
  * a table that names one id twice, or chains one alias onto another.

Usage:
    ./scripts/player-id-audit.sh                       # latest capture, ./archive
    ./scripts/player-id-audit.sh --archive /path/to/archive
    ./scripts/player-id-audit.sh --directory a-p01.json a-p02.json
    ./scripts/player-id-audit.sh --aliases other-table.json --show-aliases

Reads the directory in either shape the league has served it — ACF fields as
`{value, …}` objects, and as bare scalars since 2026-11-12 (caveat 54). Reads
every boxscore snapshot, not only each game's last, because ingest mints a player
row for any id any snapshot carried. Standard library only.
"""

from __future__ import annotations

import argparse
import collections
import difflib
import glob
import json
import os
import re
import sys
import unicodedata

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DEFAULT_ALIASES = os.path.join(REPO, "src", "WpblStats.Core", "Curation", "player-id-aliases.json")
CAPTURE_STAMP = re.compile(r"^(?P<stamp>.+)-p\d+\.json$")


def acf_value(acf: dict, name: str) -> str:
    """An ACF field as text, whichever shape it arrived in."""
    field = acf.get(name)
    if isinstance(field, dict):
        field = field.get("value")
    if field is None or isinstance(field, (dict, list)):
        return ""
    return str(field).strip()


def latest_capture(archive: str) -> list[str]:
    pages = sorted(glob.glob(os.path.join(archive, "wp", "players", "*-p*.json")))
    if not pages:
        sys.exit(f"no directory capture under {archive}/wp/players/ — pass --directory")
    stamp = CAPTURE_STAMP.match(os.path.basename(pages[-1])).group("stamp")
    return [p for p in pages if os.path.basename(p).startswith(stamp + "-p")]


def load_directory(pages: list[str]) -> list[dict]:
    records = []
    for page in pages:
        with open(page, encoding="utf-8") as f:
            body = json.load(f)
        if not isinstance(body, list):
            sys.exit(f"{page}: not an array of records")
        for record in body:
            acf = record.get("acf") if isinstance(record.get("acf"), dict) else {}
            name = f"{acf_value(acf, 'first_name')} {acf_value(acf, 'last_name')}".strip()
            if not name and isinstance(record.get("title"), dict):
                name = re.sub(r"<[^>]+>", "", record["title"].get("rendered", "")).strip()
            records.append({
                "slug": record.get("slug") or "",
                "sid": acf_value(acf, "stats_player_id"),
                "name": name,
                "status": acf_value(acf, "player_status"),
            })
    return records


def load_aliases(path: str) -> list[dict]:
    with open(path, encoding="utf-8") as f:
        return json.load(f)["aliases"]


def scan_boxscores(archive: str) -> dict:
    """Every player id any boxscore snapshot carries, and what it played as."""
    seen = collections.defaultdict(lambda: {
        "names": collections.Counter(), "teams": set(), "games": set(), "dates": set()})
    teams = {}
    root = os.path.join(archive, "rest", "boxscore")
    if not os.path.isdir(root):
        sys.exit(f"no boxscores under {root} — pass --archive")
    for game in sorted(os.listdir(root)):
        for snapshot in sorted(glob.glob(os.path.join(root, game, "*.json"))):
            try:
                with open(snapshot, encoding="utf-8") as f:
                    body = json.load(f)
            except (OSError, ValueError):
                continue
            box = body.get("boxscore", body) if isinstance(body, dict) else None
            if not isinstance(box, dict):
                continue
            day = (box.get("source_updated_at") or "")[:10] or os.path.basename(snapshot)[:8]
            for team in box.get("teams") or []:
                teams[team.get("id")] = team.get("name") or team.get("id")
                for player in team.get("players") or []:
                    pid = player.get("id") or ""
                    if not pid:
                        continue  # bench rows the feed serves without an id (caveat 9)
                    entry = seen[pid]
                    entry["names"][player.get("name") or ""] += 1
                    entry["teams"].add(team.get("id"))
                    entry["games"].add(game)
                    entry["dates"].add(day)
    return {"players": seen, "teams": teams}


def fold(name: str) -> str:
    name = name.replace("’", "'")
    return "".join(c for c in unicodedata.normalize("NFKD", name.lower()) if c.isalnum())


def candidates(names, records, count=3):
    scored = []
    for record in records:
        score = max((difflib.SequenceMatcher(None, fold(n), fold(record["name"])).ratio()
                     for n in names if n), default=0.0)
        scored.append((score, record))
    scored.sort(key=lambda pair: -pair[0])
    return scored[:count]


def describe(pid, feed, teams):
    if pid not in feed:
        return "no games"
    entry = feed[pid]
    names = ", ".join(f"{n!r}×{c}" for n, c in entry["names"].most_common())
    clubs = ", ".join(sorted(f"{teams.get(t, t)} ({t})" for t in entry["teams"]))
    dates = sorted(entry["dates"])
    games = len(entry["games"])
    return f"feed {names} | {clubs} | {dates[0]}..{dates[-1]}, {games} game{'s' if games != 1 else ''}"


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--archive", default=os.path.join(REPO, "archive"),
                        help="Archive root holding rest/boxscore/ (default: ./archive)")
    parser.add_argument("--directory", nargs="+", metavar="PAGE",
                        help="directory capture pages (default: the latest capture in the archive)")
    parser.add_argument("--aliases", default=DEFAULT_ALIASES,
                        help="the alias table (default: the checked-in one)")
    parser.add_argument("--show-aliases", action="store_true",
                        help="also print each alias beside the record it names, as evidence")
    args = parser.parse_args()

    pages = args.directory or latest_capture(args.archive)
    records = load_directory(pages)
    aliases = load_aliases(args.aliases)
    scan = scan_boxscores(args.archive)
    feed, teams = scan["players"], scan["teams"]

    by_sid = {r["sid"]: r for r in records if r["sid"]}
    by_slug = {r["slug"]: r for r in records if r["slug"]}
    print(f"directory: {len(records)} records from {', '.join(os.path.basename(p) for p in pages)}")
    print(f"boxscores: {len(feed)} player ids with games")
    shown = os.path.relpath(args.aliases, REPO) if args.aliases.startswith(REPO + os.sep) else args.aliases
    print(f"aliases:   {len(aliases)} in {shown}")

    problems = []
    alias_ids = collections.Counter(a["providerId"] for a in aliases)
    target_sids = {a.get("statsPlayerId") for a in aliases if a.get("statsPlayerId")}
    resolved = {}
    for alias in aliases:
        pid, sid, slug = alias["providerId"], alias.get("statsPlayerId"), alias.get("slug")
        if alias_ids[pid] > 1:
            problems.append(f"{pid}: aliased more than once")
        if bool(sid) == bool(slug):
            problems.append(f"{pid}: names its record by both or neither of statsPlayerId and slug")
            continue
        if pid in target_sids:
            problems.append(f"{pid}: is itself an alias target — the table chains")
        target = by_sid.get(sid) if sid else by_slug.get(slug)
        if target is None:
            problems.append(f"{pid}: names {'stats_player_id ' + sid if sid else 'slug ' + slug}, "
                            "which no directory record carries any more")
            continue
        if pid in by_sid:
            problems.append(f"{pid}: the directory now names this id itself ({by_sid[pid]['slug']}); "
                            "the alias is dead, remove it")
            continue
        resolved[pid] = target

    if args.show_aliases:
        print("\naliases, beside the id their record names:")
        for alias in sorted(aliases, key=lambda a: a["name"]):
            pid = alias["providerId"]
            target = resolved.get(pid)
            print(f"  {pid} -> {alias.get('statsPlayerId') or alias.get('slug')} "
                  f"({target['name'] if target else '??'}; table says {alias['name']!r})")
            print(f"      alias:  {describe(pid, feed, teams)}")
            if target and target["sid"]:
                print(f"      record: {describe(target['sid'], feed, teams)}")

    missing = sorted((pid for pid in feed if pid not in by_sid and pid not in resolved),
                     key=lambda pid: feed[pid]["names"].most_common(1)[0][0])
    direct = sum(1 for pid in feed if pid in by_sid)
    via_alias = sum(1 for pid in feed if pid in resolved)
    print(f"\njoined directly: {direct}, via an alias: {via_alias}, unaliased: {len(missing)}")

    for pid in missing:
        print(f"\nUNALIASED {pid}")
        print(f"  {describe(pid, feed, teams)}")
        for score, record in candidates(feed[pid]["names"], records):
            key = f"sid {record['sid']}" if record["sid"] else f"slug {record['slug']}"
            print(f"  candidate {score:.2f} {record['name']!r} ({key}, {record['status'] or 'no status'})")

    for problem in problems:
        print(f"\nTABLE {problem}")

    return 1 if missing or problems else 0


if __name__ == "__main__":
    sys.exit(main())
