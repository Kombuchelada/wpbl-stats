using System.Globalization;
using System.Text;
using WpblStats.Core.Archive;

namespace WpblStats.Capture;

/// <summary>
/// Capture's local copy of the Archive: the directory bytes land in the instant they
/// arrive, before anything parses or syncs them. Keys match the Archive's layout
/// (<c>rest/games/&lt;stamp&gt;.json</c>, <c>rest/boxscore/&lt;game&gt;/&lt;stamp&gt;.json</c>,
/// <c>rest/standings/&lt;season&gt;/&lt;stamp&gt;.json</c>, <c>ws/&lt;game&gt;/&lt;date&gt;.jsonl</c>)
/// because that layout is an interface —
/// ingest and <c>capture.py</c> both read it (ADR-0003). Only this class knows how a key
/// becomes a path.
/// </summary>
public sealed class WorkingCopy(string rootPath) : IDisposable
{
    /// <summary>A working copy is an archive on a filesystem, so snapshots are written
    /// through the same store ingest would read them through.</summary>
    private readonly FilesystemArchiveStore _files = new(rootPath);

    private readonly Dictionary<string, FileStream> _frameLogs = [];
    private readonly Lock _gate = new();

    public string RootPath { get; } = rootPath;

    /// <summary>Whether the last attempt to write to disk succeeded. A working copy that
    /// cannot be written to — a full disk, most likely — is a dead capture, and the
    /// dead-man's switch reports on this as much as on the sync (ADR-0003).</summary>
    public bool Healthy { get; private set; } = true;

    /// <summary>A filename-safe UTC stamp that sorts lexicographically, matching
    /// <c>capture.py</c>'s so the two archives interleave and diff.</summary>
    public static string Stamp(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyyMMddTHHmmss.ffffff", CultureInfo.InvariantCulture) + "Z";

    /// <summary>Writes a response body exactly as received. Never re-serialize.</summary>
    public async Task WriteSnapshotAsync(string key, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        try
        {
            await _files.WriteAsync(key, body, cancellationToken);
            Healthy = true;
        }
        catch
        {
            Healthy = false;
            throw;
        }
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
            try
            {
                if (!_frameLogs.TryGetValue(key, out var log))
                {
                    var path = ToPath(key);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    // Shared read: the sync loop uploads this file while it is being written.
                    log = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                    _frameLogs[key] = log;
                }

                log.Write(Encoding.UTF8.GetBytes(line + "\n"));
                log.Flush(flushToDisk: false);
                Healthy = true;
            }
            catch
            {
                Healthy = false;
                throw;
            }
        }
    }

    /// <summary>
    /// Every object in the working copy, by key. Half-written snapshots and capture's own
    /// bookkeeping are not Archive objects, so they are not here.
    /// </summary>
    public IEnumerable<(string Key, FileInfo File)> EnumerateObjects()
    {
        if (!Directory.Exists(RootPath))
            yield break;

        foreach (var path in Directory.EnumerateFiles(RootPath, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith('.') || name.EndsWith(".part", StringComparison.Ordinal))
                continue;

            yield return (ToKey(path), new FileInfo(path));
        }
    }

    /// <summary>Opens an object for reading while capture may be appending to it.</summary>
    public Stream OpenRead(string key) =>
        new FileStream(ToPath(key), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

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

    private string ToKey(string path) =>
        Path.GetRelativePath(RootPath, path).Replace(Path.DirectorySeparatorChar, '/');
}
