using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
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
public sealed class WorkingCopy(string rootPath, ILogger<WorkingCopy>? logger = null) : IDisposable
{
    /// <summary>A working copy is an archive on a filesystem, so snapshots are written
    /// through the same store ingest would read them through.</summary>
    private readonly FilesystemArchiveStore _files = new(rootPath);

    private readonly Dictionary<string, FileStream> _frameLogs = [];
    private readonly Lock _gate = new();

    /// <summary>What a body is, for the purpose of telling it from the one before it in
    /// the same series. Length as well as hash because it costs nothing and a collision
    /// here would file the wrong thing forever.</summary>
    private readonly record struct SnapshotFingerprint(long Length, string Hash);

    /// <summary>
    /// The newest body filed in each snapshot series, keyed by series. A missing entry
    /// means the series has not been looked at yet; a null value means it has, and there
    /// was nothing on disk to compare against.
    /// </summary>
    private readonly Dictionary<string, SnapshotFingerprint?> _newestFiled = [];

    /// <summary>Guards <see cref="_newestFiled"/>. Its own lock rather than
    /// <see cref="_gate"/>: seeding a series reads a file, and a frame arriving on some
    /// other game's socket must not wait behind that.</summary>
    private readonly Lock _dedupGate = new();

    public string RootPath { get; } = rootPath;

    /// <summary>Whether the last attempt to write to disk succeeded. A working copy that
    /// cannot be written to — a full disk, most likely — is a dead capture, and the
    /// dead-man's switch reports on this as much as on the sync (ADR-0003).</summary>
    public bool Healthy { get; private set; } = true;

    /// <summary>A filename-safe UTC stamp that sorts lexicographically, matching
    /// <c>capture.py</c>'s so the two archives interleave and diff.</summary>
    public static string Stamp(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyyMMddTHHmmss.ffffff", CultureInfo.InvariantCulture) + "Z";

    /// <summary>
    /// Writes a response body exactly as received. Never re-serialize.
    /// <para>
    /// A body byte-identical to the newest one already filed in the same series is not
    /// filed again (#57): the schedule is polled every 60 seconds and changes six times a
    /// day, so 1,433 of a day's 1,439 snapshots were a copy of their predecessor. What the
    /// Archive records is each distinct body and when it first appeared, which is the
    /// question every reader of it actually asks; a repeat costs a log line instead of an
    /// object. Comparison is against the immediate predecessor only, so a body that comes
    /// back after another one is filed again — the Archive still says when each state was
    /// observed.
    /// </para>
    /// <para>
    /// Only <c>rest/</c> snapshots are compared. <c>wp/</c> pages are captured daily, so
    /// there is nothing to save, and frame logs are appended to rather than written here.
    /// </para>
    /// </summary>
    /// <returns>Whether the body was filed. False means it was a repeat.</returns>
    public async Task<bool> WriteSnapshotAsync(string key, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        var series = SeriesOf(key);
        var fingerprint = series is null ? default : Fingerprint(body.Span);
        if (series is not null && IsRepeat(series, fingerprint))
        {
            logger?.LogDebug("{Series}: byte-identical to the newest snapshot filed; not filed as {Key}", series, key);
            await ProveWritableAsync(key, cancellationToken);
            return false;
        }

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

        if (series is not null)
        {
            lock (_dedupGate)
                _newestFiled[series] = fingerprint;
        }

        return true;
    }

    /// <summary>
    /// Capture's own liveness file, written whenever a snapshot is skipped as a repeat.
    /// <para>
    /// <see cref="Healthy"/> is the dead-man's switch's view of the disk (ADR-0003), and
    /// before #57 every poll proved the disk by writing to it. A skipped write proves
    /// nothing, and the schedule changes six times a day — so a full disk could sit
    /// unnoticed for hours behind a switch still reporting in, which is precisely the
    /// failure the switch exists to catch. One small write-then-rename per skip keeps that
    /// claim true, at a cost of a few dozen bytes a minute.
    /// </para>
    /// <para>
    /// A dotfile, so it is a machine's bookkeeping about the Archive rather than a part of
    /// it: <see cref="EnumerateObjects"/>, the sync and the rclone filters in
    /// <c>scripts/archive-lib.sh</c> all exclude it, so nothing of it reaches the bucket.
    /// </para>
    /// </summary>
    private const string WritableProbeKey = ".capture-writable";

    /// <summary>
    /// Puts the one write a skipped snapshot still owes the disk. Throws exactly as a
    /// failed snapshot write does: a working copy that has stopped accepting writes is a
    /// dead capture whichever write discovered it.
    /// </summary>
    private async Task ProveWritableAsync(string skippedKey, CancellationToken cancellationToken)
    {
        try
        {
            await _files.WriteAsync(
                WritableProbeKey,
                Encoding.UTF8.GetBytes($"{DateTimeOffset.UtcNow:O} {skippedKey}\n"),
                cancellationToken);
            Healthy = true;
        }
        catch
        {
            Healthy = false;
            throw;
        }
    }

    /// <summary>
    /// The series a snapshot belongs to: its key's directory, which is what the Archive's
    /// layout uses to group successive observations of one subject — <c>rest/games</c>,
    /// <c>rest/boxscore/&lt;game&gt;</c>, <c>rest/standings/&lt;season&gt;</c>,
    /// <c>rest/activity/&lt;game&gt;</c>. Null for keys that are not compared at all.
    /// </summary>
    private static string? SeriesOf(string key)
    {
        if (!key.StartsWith("rest/", StringComparison.Ordinal))
            return null;

        var slash = key.LastIndexOf('/');
        return slash <= 0 ? null : key[..slash];
    }

    /// <summary>
    /// Whether this body is what the series already ends with. The first question asked
    /// about a series is answered from disk, so a capture restart does not file one
    /// duplicate per series on its first cycle.
    /// </summary>
    private bool IsRepeat(string series, SnapshotFingerprint fingerprint)
    {
        lock (_dedupGate)
        {
            if (!_newestFiled.TryGetValue(series, out var newest))
                _newestFiled[series] = newest = NewestOnDisk(series);

            return newest == fingerprint;
        }
    }

    /// <summary>
    /// The newest object already in a series in this working copy, or null if there is
    /// none. Keys sort oldest-to-newest (ADR-0003), so the newest is the last of them.
    /// </summary>
    private SnapshotFingerprint? NewestOnDisk(string series)
    {
        var directory = ToPath(series);
        if (!Directory.Exists(directory))
            return null;

        var newest = Directory.EnumerateFiles(directory)
            .Where(path => IsObject(Path.GetFileName(path)))
            .Order(StringComparer.Ordinal)
            .LastOrDefault();
        if (newest is null)
            return null;

        try
        {
            return Fingerprint(File.ReadAllBytes(newest));
        }
        catch (IOException ex)
        {
            // An unreadable predecessor costs one duplicate object, not a capture: the
            // snapshot in hand still has to be filed, and this is the cheap half.
            logger?.LogWarning(ex, "{Series}: could not read {Path} to compare against", series, newest);
            return null;
        }
    }

    private static SnapshotFingerprint Fingerprint(ReadOnlySpan<byte> body) =>
        new(body.Length, Convert.ToHexString(SHA256.HashData(body)));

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
            if (!IsObject(Path.GetFileName(path)))
                continue;

            yield return (ToKey(path), new FileInfo(path));
        }
    }

    /// <summary>Whether a file in the working copy is an Archive object, rather than a
    /// machine's bookkeeping about one or a write still in flight.</summary>
    private static bool IsObject(string fileName) =>
        !fileName.StartsWith('.') && !fileName.EndsWith(".part", StringComparison.Ordinal);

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
