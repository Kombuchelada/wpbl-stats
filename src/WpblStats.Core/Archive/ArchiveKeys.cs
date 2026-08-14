namespace WpblStats.Core.Archive;

/// <summary>Reading archive keys for what they encode beyond identity.</summary>
public static class ArchiveKeys
{
    /// <summary>
    /// Orders two archive keys by capture time, comparing the stamped filename rather than
    /// the whole key. Capture names every object <c>&lt;prefix&gt;/…/&lt;stamp&gt;…json</c>
    /// with a lexicographically sortable UTC stamp, so the filename is the part that
    /// carries the order — and the prefix actively gets in the way once two of them feed
    /// the same rows: <c>rest/activity/</c> sorts before <c>rest/boxscore/</c> whatever
    /// their stamps, which would freeze every tracking row the embed wrote against every
    /// page of the complete list, and flip-flop the ones the complete list added.
    /// </summary>
    /// <remarks>
    /// Only a total order over one game's snapshots is claimed, and only to the second.
    /// Within one second the tie-break falls to whatever follows the stamp, which is
    /// arbitrary — across prefixes, and across the two stamp widths in the Archive
    /// (capture.py wrote whole seconds, the .NET capture writes microseconds). That is
    /// what two snapshots of one capture pass deserve: they hold the same reading of the
    /// same game.
    /// </remarks>
    public static int CompareCaptureOrder(string key, string other) =>
        FileName(key).CompareTo(FileName(other), StringComparison.Ordinal);

    private static ReadOnlySpan<char> FileName(string key) =>
        key.AsSpan(key.LastIndexOf('/') + 1);
}
