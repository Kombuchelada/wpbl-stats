using System.Globalization;

namespace WpblStats.Capture;

/// <summary>
/// Capture's local copy of the Archive: the directory bytes land in the instant they
/// arrive, before anything parses or syncs them. Keys match the Archive's layout
/// (<c>rest/games/&lt;stamp&gt;.json</c>, <c>rest/boxscore/&lt;game&gt;/&lt;stamp&gt;.json</c>,
/// <c>ws/&lt;game&gt;/&lt;date&gt;.jsonl</c>) because that layout is an interface —
/// ingest and <c>capture.py</c> both read it (ADR-0003).
/// </summary>
public sealed class WorkingCopy(string rootPath) : IDisposable
{
    private readonly Dictionary<string, FileStream> _frameLogs = [];
    private readonly Lock _gate = new();

    public string RootPath { get; } = rootPath;

    /// <summary>A filename-safe UTC stamp that sorts lexicographically, matching
    /// <c>capture.py</c>'s so the two archives interleave and diff.</summary>
    public static string Stamp(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyyMMddTHHmmss.ffffff", CultureInfo.InvariantCulture) + "Z";

    /// <summary>Writes a response body exactly as received. Never re-serialize.</summary>
    public async Task WriteSnapshotAsync(string key, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        var path = ToPath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Write-then-rename: a reader — the sync loop, or an ingest pointed at this
        // directory — must never see half a snapshot.
        var partial = path + ".part";
        await File.WriteAllBytesAsync(partial, body, cancellationToken);
        File.Move(partial, path, overwrite: true);
    }

    /// <summary>
    /// Appends one line to a game's frame log, flushed immediately: an abrupt kill costs
    /// at most the frame in flight. Called from every game's socket loop, so it locks.
    /// </summary>
    public void AppendFrameLine(string gameId, DateTimeOffset at, string line)
    {
        var day = at.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var key = $"ws/{gameId}/{day}.jsonl";

        lock (_gate)
        {
            if (!_frameLogs.TryGetValue(key, out var log))
            {
                var path = ToPath(key);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                // Shared read: the sync loop uploads this file while it is being written.
                log = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                _frameLogs[key] = log;
            }

            var bytes = System.Text.Encoding.UTF8.GetBytes(line + "\n");
            log.Write(bytes);
            log.Flush(flushToDisk: false);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var log in _frameLogs.Values)
                log.Dispose();
            _frameLogs.Clear();
        }
    }

    private string ToPath(string key) =>
        Path.Combine(RootPath, key.Replace('/', Path.DirectorySeparatorChar));
}
