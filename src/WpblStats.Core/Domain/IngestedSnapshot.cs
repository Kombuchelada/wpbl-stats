namespace WpblStats.Core.Domain;

/// <summary>
/// The ingest worker's restart ledger: one row per archived snapshot file that has
/// been successfully ingested. The archive is append-only and grows all season, so
/// without this a restarted worker would replay it from file 1. Failed snapshots are
/// deliberately never recorded — they keep retrying every poll, restarts included.
/// </summary>
public class IngestedSnapshot
{
    /// <summary>
    /// The ingest code that this ledger is written by. Bump it in the same commit as a
    /// change that has to see snapshots the running deploy already ingested — a new column,
    /// a field the old parser dropped — and every row below it stops counting as ingested,
    /// so the next process start replays the archive through the new code (issue #72).
    /// Not for a change to how something is *derived* from rows already stored: those are
    /// cheaper to re-derive in place than to replay a season of objects for.
    /// </summary>
    /// <remarks>
    /// 3 — a boxscore line grew the categories the parser already read and the domain
    /// dropped: batting 2B/3B/HR/HBP/SB/CS/SF/SH/GIDP, pitching BF/HBP/HR (issue #137).
    /// Every game of the season is already ledgered, so without the bump the new columns
    /// would read 0 on every game played so far and fill in only from the next snapshot.
    /// <para>
    /// 4 — fielding lines, which the parser did not read at all: the boxscore's
    /// <c>fielding</c> sub-object was dropped at the wire type (issue #127). Unlike 3 this
    /// is a whole table rather than columns on one, so without the bump every game played
    /// so far would have no fielding row at all rather than a zeroed one.
    /// </para>
    /// <para>
    /// 5 — the published lines (ADR-0011, issue #166), which are written from the payload
    /// at ingest and so exist for no game already ledgered. Two whole tables this time,
    /// and the readers that move onto them next would otherwise find a season's worth of
    /// games with no published line at all — a short total rather than a missing column.
    /// </para>
    /// <para>
    /// 6 — three parser fixes to the play-by-play derivation, landed together: a batter who
    /// reached on a fielding misplay the feed did not call an error (caveat 49), the infield
    /// fly and the dropped foul ball (caveat 50), and the sacrifice bunt a fielder threw
    /// away (caveat 51). Unlike 3, 4 and 5 this adds no column and no table — it changes
    /// what the existing derivation *computes* from bytes already ingested, which is the
    /// other reason to bump: the ledger would otherwise treat every game as done and the
    /// three games these fixes unquarantine would keep publishing the league's figures
    /// until the provider happened to send a new snapshot of each.
    /// </para>
    /// <para>
    /// 7 — the count of league game records that joined to no game
    /// (<see cref="LeagueGameJoin"/>, issue #210), which is written at league-games ingest
    /// and so exists for no snapshot already ledgered. A new table like 4 and 5, but the
    /// reason to bump is the cadence rather than the shape: the league's collections are
    /// captured once a day, so without this the page that renders the number would say
    /// nothing at all for up to a day after the deploy — and the day it lands is the first
    /// day of a postseason whose eleven fixtures are the whole reason for counting.
    /// </para>
    /// <para>
    /// 8 — the phase every game is classified into (ADR-0012, issue #212), written at
    /// games-index ingest and so holding, for every game already ledgered, whatever the
    /// migration put there. That placeholder is the reason to bump rather than the column
    /// being new: it says regular season for all fifty-nine games played, which is right,
    /// and it is right by having been asserted rather than by having been read. Phase
    /// joins the key the season lines are grouped on next (#213), so a placeholder that
    /// happens to agree today is a wrong total the first time it does not — and unlike
    /// version 7's cadence argument, no games-index snapshot rewrites a game the newest
    /// index has stopped serving, which is exactly what the provider does to a superseded
    /// entry (caveat 2). The replay makes every phase on every row the classifier's own
    /// reading of the bytes the row came from.
    /// </para>
    /// <para>
    /// 9 — the player id alias table (<see cref="Curation.PlayerIdAliases"/>, issue #226),
    /// which the directory ingest applies to every id of a woman the league's record does
    /// not name. Version 7's cadence argument, with the cadence gone: the directory is still
    /// captured daily, but since 2026-11-12 it arrives in a shape the ingest reads nothing
    /// from (docs/api-recon.md caveat 54), so no new snapshot will ever carry the aliases
    /// to the database. The replay re-reads the formatted snapshots already in the Archive
    /// through the new code, and the last of them leaves every aliased id with her record.
    /// </para>
    /// <para>
    /// 10 — one season line per woman per phase, not per provider id (issue #227): every id
    /// of a woman the feed knows by several is grouped under her canonical player
    /// (<see cref="Player.CanonicalProviderId"/>), which the migration can only backfill as
    /// "every player is her own". A column and a rule like 8's, bumped for 8's reason: the
    /// placeholder agrees with today's totals by construction, and stops agreeing the moment
    /// the rule is applied, which nothing does until a box score arrives — and in the
    /// off-season none will. The replay recomputes every total under the new key.
    /// </para>
    /// <para>
    /// 11 — the team id alias table (<see cref="Curation.TeamIdAliases"/>, issue #236), and
    /// the club's canonical team (<see cref="Team.CanonicalProviderId"/>) it writes. Version
    /// 9's reason, for the league's team records this time: the league ingest now decorates
    /// a club's postseason rows with its crest, colours and post id, but the
    /// <c>wpbl_team</c> collection has arrived unformatted since 2026-11-12 too (caveat 54),
    /// so no new snapshot will ever bring them. The replay re-reads the formatted ones
    /// already in the Archive, and re-runs the games-index upsert that writes the
    /// canonical id before they are applied.
    /// </para>
    /// </remarks>
    public const int CurrentVersion = 11;

    public int Id { get; set; }

    /// <summary>File path relative to the archive root, e.g. <c>rest/games/….json</c>.</summary>
    public required string Path { get; set; }

    public DateTimeOffset IngestedAt { get; set; }

    /// <summary>
    /// The <see cref="CurrentVersion"/> in force when this row was written. Rows that
    /// predate the column are stamped with the version current at migration time rather
    /// than zero: they were ingested by code that agrees with it, and defaulting them to
    /// "older than anything" would replay the whole archive on the deploy that added the
    /// column, for nothing.
    /// </summary>
    public int Version { get; set; }
}
