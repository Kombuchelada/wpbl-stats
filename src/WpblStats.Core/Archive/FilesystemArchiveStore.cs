namespace WpblStats.Core.Archive;

/// <summary>An <see cref="IArchiveStore"/> over an archive directory on local disk.</summary>
public sealed class FilesystemArchiveStore(string rootPath) : IArchiveStore
{
    public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken = default)
    {
        // Only descend into the directory portion of the prefix; enumerating the whole
        // archive would drag the (large) websocket capture tree into every poll.
        var directoryPrefix = prefix[..(prefix.LastIndexOf('/') + 1)];
        var directory = ToPath(directoryPrefix);
        if (!Directory.Exists(directory))
            return Task.FromResult<IReadOnlyList<string>>([]);

        IReadOnlyList<string> keys = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(file => directoryPrefix + Path.GetRelativePath(directory, file).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(key => key.StartsWith(prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();
        return Task.FromResult(keys);
    }

    public Task<string> ReadAsync(string key, CancellationToken cancellationToken = default)
    {
        var path = ToPath(key);
        // Surface the store key rather than the machine-local path: callers (and the
        // contract) speak in keys, and a Spaces implementation has no path to offer.
        return File.Exists(path)
            ? File.ReadAllTextAsync(path, cancellationToken)
            : throw new FileNotFoundException($"No archive object with key '{key}'", key);
    }

    private string ToPath(string key) =>
        Path.Combine(rootPath, key.Replace('/', Path.DirectorySeparatorChar));
}
