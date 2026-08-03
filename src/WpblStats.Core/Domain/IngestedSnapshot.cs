namespace WpblStats.Core.Domain;

/// <summary>
/// The ingest worker's restart ledger: one row per archived snapshot file that has
/// been successfully ingested. The archive is append-only and grows all season, so
/// without this a restarted worker would replay it from file 1. Failed snapshots are
/// deliberately never recorded — they keep retrying every poll, restarts included.
/// </summary>
public class IngestedSnapshot
{
    public int Id { get; set; }

    /// <summary>File path relative to the archive root, e.g. <c>rest/games/….json</c>.</summary>
    public required string Path { get; set; }

    public DateTimeOffset IngestedAt { get; set; }
}
