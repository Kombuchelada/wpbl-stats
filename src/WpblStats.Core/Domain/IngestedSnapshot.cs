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
    /// </remarks>
    public const int CurrentVersion = 4;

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
