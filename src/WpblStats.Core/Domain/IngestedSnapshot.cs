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
    public const int CurrentVersion = 1;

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
