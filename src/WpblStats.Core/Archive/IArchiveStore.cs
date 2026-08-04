namespace WpblStats.Core.Archive;

/// <summary>
/// Read-side seam over the Archive: raw captured objects addressed by <c>/</c>-separated
/// keys relative to the archive root (e.g. <c>rest/games/20260803T031324Z.json</c>).
/// Implementations exist for the local filesystem and (later) the Spaces bucket; ingest
/// reads exclusively through this interface so its topology assumptions stay out of the
/// worker.
/// </summary>
public interface IArchiveStore
{
    /// <summary>
    /// Lists every object key starting with <paramref name="prefix"/>, at any depth,
    /// in lexicographic (ordinal) key order. Archive filenames embed the capture
    /// timestamp, so this order is also oldest-to-newest — ingest relies on it to let
    /// newer snapshots win. An unknown prefix yields an empty list, not an error.
    /// </summary>
    Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads an object's full content as text. Throws <see cref="FileNotFoundException"/>
    /// (with the key in the message) when no object has the given key.
    /// </summary>
    Task<string> ReadAsync(string key, CancellationToken cancellationToken = default);
}
