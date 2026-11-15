#!/usr/bin/env python3
"""Which player and team ids have games but no league record to name them.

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
**It only suggests**: the name match here is a hint for the person curating the
table, and the site itself never matches on names ("join on the ids, never the
names").

It also checks the table against the directory it is given, which can change
under it:

  * an alias whose target record is gone (a slug renamed, an id re-pointed) — the
    ids behind it are back to rendering the feed's name;
  * an alias for an id some record now names itself — the alias is redundant and
    should go. Ingest lets the record win only when the two are on the same
    directory page; across pages this report is what catches it;
  * a table that names one id twice, or chains one alias onto another.

Teams get the same audit, against the league's `wpbl_team` records and the team
alias table, `src/WpblStats.Core/Curation/team-id-aliases.json`. The provider
files the postseason under a season of its own and gives every club a new team id
for it, and a record's `stats_team_id` names only the regular season's
(caveat 55). It lists every team id the boxscores or the games index carry — the
index is where ingest makes a team row, so a schedule can carry an id before any
box score does — that no record names and no alias reaches, and checks that table
the same four ways: a target no record names any more, an alias a record now
names itself, an id aliased twice, and a chain. There are four clubs, so it suggests no candidates: the club's name and
dates beside the id are enough.

By default it reads the newest capture of each collection ingest would actually
apply: the newest one with records whose ACF fields are all `{value, …}` objects,
the same test as `Acf.IsFormatted`. Captures since 2026-11-12 serve the fields as
bare scalars (caveat 54); ingest skips those records, so the site still shows an
older capture, and so does this. It says which capture it used and how many newer
ones it skipped. `--directory` and `--teams` read the pages given instead, and
refuse them the same way if ingest would apply none of their records.

Usage:
    ./scripts/player-id-audit.sh                       # newest applied capture, ./archive
    ./scripts/player-id-audit.sh --archive /path/to/archive
    ./scripts/player-id-audit.sh --directory a-p01.json a-p02.json
    ./scripts/player-id-audit.sh --aliases other-table.json --show-aliases
    ./scripts/player-id-audit.sh --teams t-p01.json --team-aliases other-teams.json

Exit status:
    0  every player and team id with games is reached, and both tables check out
    1  an unaliased id or a table problem, each printed — and nothing else
    2  the audit could not run: a missing archive or capture, a capture ingest
       would not apply, an unreadable alias table, bad arguments, or a bug

The archive is the provider's bytes and is read as untrusted: malformed snapshots,
rows and records are skipped and counted rather than crashing the audit, and every
string from the feed or the directory is printed escaped. Reads every boxscore
snapshot and every games-index capture, not only the last, because ingest mints a
player or team row for any id any snapshot carried. Standard library only.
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
import traceback
import unicodedata

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DEFAULT_ALIASES = os.path.join(REPO, "src", "WpblStats.Core", "Curation", "player-id-aliases.json")
DEFAULT_TEAM_ALIASES = os.path.join(REPO, "src", "WpblStats.Core", "Curation", "team-id-aliases.json")
CAPTURE_PAGE = re.compile(r"^(?P<stamp>.+)-p\d+\.json$")
ISO_DAY = re.compile(r"^\d{4}-\d{2}-\d{2}")


class InputError(Exception):
    """The audit cannot run on what it was given. Exit 2."""


class Unapplied(InputError):
    """A league capture ingest would apply none of."""


def esc(value: str) -> str:
    """A string from the archive, safe to print bare: control characters escaped."""
    return value.encode("unicode_escape").decode("ascii")


def text(value) -> str:
    """A JSON scalar as text, and anything else as empty — `Acf.Text`'s rule."""
    if isinstance(value, bool) or value is None:
        return ""
    if isinstance(value, (str, int, float)):
        return str(value).strip()
    return ""


def is_formatted(acf) -> bool:
    """`Acf.IsFormatted`: a non-empty object whose every field is an object."""
    return isinstance(acf, dict) and bool(acf) and all(isinstance(v, dict) for v in acf.values())


def acf_value(acf: dict, name: str) -> str:
    """A formatted ACF field's `value`, as text."""
    field = acf.get(name)
    return text(field.get("value")) if isinstance(field, dict) else ""


def captures(archive: str, collection: str) -> list[tuple[str, list[str]]]:
    """Every capture of a league collection (`players`, `teams`), oldest first, as (stamp, pages)."""
    pages = collections.defaultdict(list)
    for path in glob.glob(os.path.join(archive, "wp", collection, "*-p*.json")):
        match = CAPTURE_PAGE.match(os.path.basename(path))
        if match:
            pages[match.group("stamp")].append(path)
    return [(stamp, sorted(pages[stamp])) for stamp in sorted(pages)]


def player_record(record: dict, acf: dict) -> dict:
    """What the audit needs of one formatted `wpbl_player` record."""
    name = f"{acf_value(acf, 'first_name')} {acf_value(acf, 'last_name')}".strip()
    title = record.get("title")
    if not name and isinstance(title, dict):
        name = re.sub(r"<[^>]+>", "", text(title.get("rendered"))).strip()
    return {
        "slug": text(record.get("slug")),
        "sid": acf_value(acf, "stats_player_id"),
        "name": name,
        "status": acf_value(acf, "player_status"),
    }


def team_record(record: dict, acf: dict) -> dict:
    """What the audit needs of one formatted `wpbl_team` record."""
    title = record.get("title")
    name = re.sub(r"<[^>]+>", "", text(title.get("rendered"))).strip() if isinstance(title, dict) else ""
    return {"sid": acf_value(acf, "stats_team_id"), "name": name}


# Per collection: the directory under wp/, what its records are called, and the reader.
PLAYERS = ("players", "directory", player_record)
TEAMS = ("teams", "team", team_record)


def load_records(pages: list[str], kind, skipped: collections.Counter) -> list[dict]:
    """
    The records ingest would apply from these pages. Raises Unapplied when that is
    none of them, and InputError when a page is not a readable array.
    """
    _, what, read = kind
    records = []
    unformatted = 0
    for page in pages:
        try:
            with open(page, encoding="utf-8") as f:
                body = json.load(f)
        except (OSError, ValueError) as error:
            raise InputError(f"{esc(page)}: cannot read it ({esc(str(error))})") from None
        if not isinstance(body, list):
            raise InputError(f"{esc(page)}: not an array of records")
        for record in body:
            if not isinstance(record, dict):
                skipped[f"{what} records that are not objects"] += 1
                continue
            acf = record.get("acf")
            if not is_formatted(acf):
                unformatted += 1
                continue
            records.append(read(record, acf))
    if not records:
        raise Unapplied(f"{', '.join(esc(os.path.basename(p)) for p in pages)}: ingest would apply "
                        f"none of its records ({unformatted} with unformatted or no ACF fields, "
                        "docs/api-recon.md caveat 54)")
    if unformatted:
        skipped[f"{what} records with unformatted or no ACF fields"] += unformatted
    return records


def newest_applied(archive: str, kind, skipped: collections.Counter) -> tuple[list[str], list[dict], int]:
    """The newest capture ingest would apply, its records, and how many newer ones it skipped."""
    collection, what, _ = kind
    found = captures(archive, collection)
    flag = "--directory" if kind is PLAYERS else "--teams"
    if not found:
        raise InputError(f"no {what} capture under {esc(archive)}/wp/{collection}/ — pass {flag}")
    newer = 0
    for _, pages in reversed(found):
        page_skips = collections.Counter()
        try:
            records = load_records(pages, kind, page_skips)
        except InputError:
            newer += 1
            continue
        skipped.update(page_skips)
        return pages, records, newer
    raise InputError(f"none of the {len(found)} {what} captures under {esc(archive)}/wp/{collection}/ "
                     "is one ingest would apply")


def load_aliases(path: str) -> list[dict]:
    try:
        with open(path, encoding="utf-8") as f:
            table = json.load(f)
    except (OSError, ValueError) as error:
        raise InputError(f"{esc(path)}: cannot read the alias table ({esc(str(error))})") from None
    aliases = table.get("aliases") if isinstance(table, dict) else None
    if not isinstance(aliases, list) or not all(isinstance(a, dict) for a in aliases):
        raise InputError(f"{esc(path)}: not an alias table (an object whose \"aliases\" is an array of objects)")
    return [{
        "providerId": text(a.get("providerId")),
        "statsPlayerId": text(a.get("statsPlayerId")),
        "slug": text(a.get("slug")),
        "statsTeamId": text(a.get("statsTeamId")),
        "name": text(a.get("name")),
    } for a in aliases]


def scan_boxscores(archive: str, skipped: collections.Counter) -> dict:
    """Every player and team id any boxscore snapshot carries, and what it played as."""
    seen = collections.defaultdict(lambda: {
        "names": collections.Counter(), "teams": set(), "games": set(), "dates": set()})
    clubs = collections.defaultdict(lambda: {"names": collections.Counter(), "games": set(), "dates": set()})
    teams = {}
    root = os.path.join(archive, "rest", "boxscore")
    if not os.path.isdir(root):
        raise InputError(f"no boxscores under {esc(root)} — pass --archive")
    for game in sorted(os.listdir(root)):
        for snapshot in sorted(glob.glob(os.path.join(root, game, "*.json"))):
            try:
                with open(snapshot, encoding="utf-8") as f:
                    body = json.load(f)
            except (OSError, ValueError):
                skipped["boxscore snapshots that are not JSON"] += 1
                continue
            box = body.get("boxscore", body) if isinstance(body, dict) else None
            if not isinstance(box, dict) or not isinstance(box.get("teams"), list):
                skipped["boxscore snapshots without a teams array"] += 1
                continue
            stamp = box.get("source_updated_at")
            day = stamp[:10] if isinstance(stamp, str) and ISO_DAY.match(stamp) else os.path.basename(snapshot)[:8]
            for team in box["teams"]:
                if not isinstance(team, dict):
                    skipped["team rows that are not objects"] += 1
                    continue
                # A team row is a team the games index already made a row for, lineup or not.
                if text(team.get("id")):
                    club = clubs[text(team.get("id"))]
                    club["names"][text(team.get("name"))] += 1
                    club["games"].add(game)
                    club["dates"].add(day)
                players = team.get("players")
                if players is None:
                    continue  # no lineup yet: a pregame snapshot, or a postseason slot not yet filled
                team_id = text(team.get("id"))
                if not isinstance(players, list) or (players and not team_id):
                    skipped["team rows with players but no team id, or players not an array"] += 1
                    continue
                teams[team_id] = text(team.get("name")) or team_id
                for player in players:
                    if not isinstance(player, dict):
                        skipped["player rows that are not objects"] += 1
                        continue
                    pid = text(player.get("id"))
                    if not pid:
                        continue  # bench rows the feed serves without an id (caveat 9)
                    entry = seen[pid]
                    entry["names"][text(player.get("name"))] += 1
                    entry["teams"].add(team_id)
                    entry["games"].add(game)
                    entry["dates"].add(day)
    return {"players": seen, "teams": teams, "clubs": clubs}


def scan_games_index(archive: str, clubs: dict, skipped: collections.Counter) -> int:
    """Add every team id any games-index capture carries to `clubs`; returns the capture count.

    The games index is where a team row is made, so a team id is on the site from its
    first schedule entry — a postseason announced before any of its box scores, say —
    and a boxscore-only scan would not see it. An entry missing either team id is
    skipped, as ingest skips it. A club's name is counted once per game here rather
    than once per capture, so a schedule read thousands of times does not drown the
    boxscore counts beside it.
    """
    root = os.path.join(archive, "rest", "games")
    if not os.path.isdir(root):
        raise InputError(f"no games index under {esc(root)} — pass --archive")
    named = set()
    captures_read = 0
    for capture in sorted(glob.glob(os.path.join(root, "*.json"))):
        try:
            with open(capture, encoding="utf-8") as f:
                body = json.load(f)
        except (OSError, ValueError):
            skipped["games-index captures that are not JSON"] += 1
            continue
        games = body.get("games") if isinstance(body, dict) else None
        if not isinstance(games, list):
            skipped["games-index captures without a games array"] += 1
            continue
        captures_read += 1
        for entry in games:
            if not isinstance(entry, dict):
                skipped["games-index entries that are not objects"] += 1
                continue
            home, away = text(entry.get("home_team_id")), text(entry.get("away_team_id"))
            if not home or not away:
                continue  # the blank-record ghost, which ingest skips too (caveat 3)
            game = text(entry.get("game_id"))
            start = entry.get("scheduled_start")
            day = start[:10] if isinstance(start, str) and ISO_DAY.match(start) else os.path.basename(capture)[:8]
            for tid, name in ((home, text(entry.get("home_team_name"))),
                              (away, text(entry.get("away_team_name")))):
                club = clubs[tid]
                if (tid, game, name) not in named:
                    named.add((tid, game, name))
                    club["names"][name] += 1
                club["games"].add(game)
                club["dates"].add(day)
    return captures_read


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
    clubs = ", ".join(sorted(f"{teams.get(t, t)!r} ({esc(t)})" for t in entry["teams"]))
    dates = sorted(entry["dates"])
    games = len(entry["games"])
    return f"feed {names} | {clubs} | {esc(dates[0])}..{esc(dates[-1])}, {games} game{'s' if games != 1 else ''}"


def audit(args) -> int:
    skipped = collections.Counter()
    if args.directory:
        pages, newer = args.directory, None
        records = load_records(pages, PLAYERS, skipped)
    else:
        pages, records, newer = newest_applied(args.archive, PLAYERS, skipped)
    if args.teams:
        team_pages, team_newer = args.teams, None
        team_records = load_records(team_pages, TEAMS, skipped)
    else:
        team_pages, team_records, team_newer = newest_applied(args.archive, TEAMS, skipped)
    aliases = load_aliases(args.aliases)
    team_aliases = load_aliases(args.team_aliases)
    scan = scan_boxscores(args.archive, skipped)
    feed, teams, clubs = scan["players"], scan["teams"], scan["clubs"]
    schedules = scan_games_index(args.archive, clubs, skipped)

    by_sid = {r["sid"]: r for r in records if r["sid"]}
    by_slug = {r["slug"]: r for r in records if r["slug"]}
    def source(label, records, pages, newer, flag):
        print(f"{label} {len(records)} records from {', '.join(esc(os.path.basename(p)) for p in pages)}")
        if newer is None:
            print(f"           (as given by {flag})")
        else:
            print(f"           (the newest capture ingest applies; skipped {newer} newer one"
                  f"{'s' if newer != 1 else ''} it would apply none of — caveat 54)")

    def shown(path):
        return esc(os.path.relpath(path, REPO) if path.startswith(REPO + os.sep) else path)

    source("directory:", records, pages, newer, "--directory")
    source("teams:    ", team_records, team_pages, team_newer, "--teams")
    print(f"boxscores: {len(feed)} player ids with games")
    print(f"schedules: {schedules} games-index captures; {len(clubs)} team ids in them and the boxscores")
    print(f"aliases:   {len(aliases)} in {shown(args.aliases)}, {len(team_aliases)} in {shown(args.team_aliases)}")
    for what, count in sorted(skipped.items()):
        print(f"skipped:   {count} {what}")

    problems = []
    alias_ids = collections.Counter(a["providerId"] for a in aliases)
    target_sids = {a["statsPlayerId"] for a in aliases if a["statsPlayerId"]}
    resolved = {}
    for alias in aliases:
        pid, sid, slug = alias["providerId"], alias["statsPlayerId"], alias["slug"]
        if not pid:
            problems.append(f"an entry ({alias['name']!r}) has no providerId")
            continue
        if alias_ids[pid] > 1:
            problems.append(f"{esc(pid)}: aliased more than once")
        if bool(sid) == bool(slug):
            problems.append(f"{esc(pid)}: names its record by both or neither of statsPlayerId and slug")
            continue
        if pid in target_sids:
            problems.append(f"{esc(pid)}: is itself an alias target — the table chains")
        target = by_sid.get(sid) if sid else by_slug.get(slug)
        if target is None:
            problems.append(f"{esc(pid)}: names {'stats_player_id ' + esc(sid) if sid else 'slug ' + repr(slug)}, "
                            "which no directory record carries any more")
            continue
        if pid in by_sid:
            problems.append(f"{esc(pid)}: the directory now names this id itself ({by_sid[pid]['slug']!r}); "
                            "the alias is redundant, remove it")
            continue
        resolved[pid] = target

    if args.show_aliases:
        print("\naliases, beside the id their record names:")
        for alias in sorted(aliases, key=lambda a: a["name"]):
            pid = alias["providerId"]
            target = resolved.get(pid)
            print(f"  {esc(pid)} -> {esc(alias['statsPlayerId']) or repr(alias['slug'])} "
                  f"({target['name'] if target else '??'!r}; table says {alias['name']!r})")
            print(f"      alias:  {describe(pid, feed, teams)}")
            if target and target["sid"]:
                print(f"      record: {describe(target['sid'], feed, teams)}")

    missing = sorted((pid for pid in feed if pid not in by_sid and pid not in resolved),
                     key=lambda pid: feed[pid]["names"].most_common(1)[0][0])
    direct = sum(1 for pid in feed if pid in by_sid)
    via_alias = sum(1 for pid in feed if pid in resolved)
    print(f"\njoined directly: {direct}, via an alias: {via_alias}, unaliased: {len(missing)}")

    for pid in missing:
        print(f"\nUNALIASED {esc(pid)}")
        print(f"  {describe(pid, feed, teams)}")
        for score, record in candidates(feed[pid]["names"], records):
            key = f"sid {esc(record['sid'])}" if record["sid"] else f"slug {record['slug']!r}"
            print(f"  candidate {score:.2f} {record['name']!r} ({key}, {esc(record['status']) or 'no status'})")

    for problem in problems:
        print(f"\nTABLE {problem}")

    team_missing, team_problems = audit_teams(team_records, team_aliases, clubs)
    return 1 if missing or problems or team_missing or team_problems else 0


def describe_club(tid, clubs):
    entry = clubs[tid]
    names = ", ".join(f"{n!r}×{c}" for n, c in entry["names"].most_common())
    dates = sorted(entry["dates"])
    games = len(entry["games"])
    return f"feed {names} | {esc(dates[0])}..{esc(dates[-1])}, {games} game{'s' if games != 1 else ''}"


def audit_teams(records, aliases, clubs) -> tuple[list[str], list[str]]:
    """The team half: ids no record names and no alias reaches, and the table's problems."""
    by_sid = {r["sid"]: r for r in records if r["sid"]}
    problems = []
    alias_ids = collections.Counter(a["providerId"] for a in aliases)
    resolved = {}
    for alias in aliases:
        tid, sid = alias["providerId"], alias["statsTeamId"]
        if not tid or not sid:
            problems.append(f"a team entry ({alias['name']!r}, {esc(tid) or 'no providerId'}) "
                            "does not name both its providerId and its statsTeamId")
            continue
        if alias_ids[tid] > 1:
            problems.append(f"team {esc(tid)}: aliased more than once")
        if sid in alias_ids:
            problems.append(f"team {esc(tid)}: names its club by {esc(sid)}, which is itself an alias — "
                            "the table chains")
        if tid in by_sid:
            problems.append(f"team {esc(tid)}: a team record now names this id itself "
                            f"({by_sid[tid]['name']!r}); the alias is redundant, remove it")
            continue
        if sid not in by_sid:
            problems.append(f"team {esc(tid)}: names stats_team_id {esc(sid)}, "
                            "which no team record carries any more")
            continue
        resolved[tid] = by_sid[sid]

    missing = sorted(tid for tid in clubs if tid not in by_sid and tid not in resolved)
    direct = sum(1 for tid in clubs if tid in by_sid)
    via_alias = sum(1 for tid in clubs if tid in resolved)
    print(f"\nteams joined directly: {direct}, via an alias: {via_alias}, unaliased: {len(missing)}")
    # Four clubs, so no candidates by name: the records are listed whole, and the feed's
    # name and dates beside the id say which one it is.
    clubs_named = ", ".join(f"{r['name']!r} ({esc(r['sid'])})" for r in records if r["sid"])
    for tid in missing:
        print(f"\nUNALIASED TEAM {esc(tid)}")
        print(f"  {describe_club(tid, clubs)}")
        print(f"  records: {clubs_named}")
    for problem in problems:
        print(f"\nTABLE {problem}")
    return missing, problems


def main() -> int:
    parser = argparse.ArgumentParser(
        description=__doc__.split("\n\n")[0],
        epilog="Exit 0: all reached. 1: unaliased ids or table problems. 2: the audit could not run.")
    parser.add_argument("--archive", default=os.path.join(REPO, "archive"),
                        help="Archive root holding rest/boxscore/, rest/games/, wp/players/ and wp/teams/ "
                             "(default: ./archive)")
    parser.add_argument("--directory", nargs="+", metavar="PAGE",
                        help="directory capture pages (default: the newest capture ingest would apply)")
    parser.add_argument("--aliases", default=DEFAULT_ALIASES,
                        help="the alias table (default: the checked-in one)")
    parser.add_argument("--show-aliases", action="store_true",
                        help="also print each alias beside the record it names, as evidence")
    parser.add_argument("--teams", nargs="+", metavar="PAGE",
                        help="team capture pages (default: the newest capture ingest would apply)")
    parser.add_argument("--team-aliases", default=DEFAULT_TEAM_ALIASES,
                        help="the team alias table (default: the checked-in one)")
    args = parser.parse_args()  # bad arguments exit 2 here

    try:
        return audit(args)
    except InputError as error:
        print(f"player-id-audit: {error}", file=sys.stderr)
        return 2
    except Exception:  # a bug, not a finding: never let it read as exit 1
        traceback.print_exc()
        print("player-id-audit: failed (above); this is not an audit result", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
