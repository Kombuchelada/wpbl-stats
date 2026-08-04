namespace WpblStats.Core.Archive;

/// <summary>
/// Write-side seam over the Archive, the twin of <see cref="IArchiveStore"/>: capture's
/// disk-to-bucket sync pushes objects through this, addressed by the same
/// <c>/</c>-separated keys.
/// </summary>
/// <remarks>
/// Deliberately a separate interface from the read side. What actually stops the web
/// process writing is its credential — read-only on the bucket (ADR-0003) — but the two
/// interfaces keep that from being the only line of defence: ingest resolves an
/// <see cref="IArchiveStore"/> and never sees a write method, so a future caller has to
/// go out of its way to attempt one.
/// </remarks>
public interface IArchiveWriter
{
    /// <summary>
    /// Writes <paramref name="content"/> at <paramref name="key"/> byte for byte,
    /// replacing whatever was there. The Archive is append-only in the sense that
    /// nothing is discarded — the bucket is versioned, so a replaced object's earlier
    /// content stays recoverable — and capture only ever replaces a growing capture file
    /// with a longer version of itself.
    /// </summary>
    Task WriteAsync(string key, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default);
}
