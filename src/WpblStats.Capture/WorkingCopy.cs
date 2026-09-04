using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using WpblStats.Core.Archive;

namespace WpblStats.Capture;

/// <summary>
/// Capture's local copy of the Archive: the directory bytes land in the instant they
/// arrive, before anything parses or syncs them. Keys match the Archive's layout
/// (<c>rest/games/&lt;stamp&gt;-&lt;offset&gt;.json</c>, <c>rest/boxscore/&lt;game&gt;/&lt;stamp&gt;.json</c>,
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

    /// <summary>
    /// Whether every attempt to write to disk has succeeded. A working copy that cannot be
    /// written to — a full disk, most likely — is a dead capture, and the dead-man's switch
    /// reports on this as much as on the sync (ADR-0003).
    /// <para>
    /// A one-way latch for the life of the process (#86): the first failed write sets this
    /// false and nothing but a restart of capture clears it. It used to mean "the most
    /// recent write worked", which was the same sentence while there was one writer per
    /// cycle and is not any more — two snapshot writers per game plus every live game's
    /// frame log means a partial failure resolves to whichever wrote last, so one writer
    /// succeeding masks another dropping what it was handed. That is exactly the failure
    /// the switch was built for.
    /// </para>
    /// <para>
    /// The cost is deliberate and operational: a single transient blip now silences the
    /// switch and keeps it silent until someone restarts capture, where before it healed
    /// itself on the next successful write. ADR-0003's posture is to die loudly rather than
    /// sit there looking alive, and capture is brought back by hand anyway — so a human
    /// looking at it is the intended outcome, not a regrettable one.
    /// </para>
    /// </summary>
    public bool Healthy => !Volatile.Read(ref _writeFailed);

    /// <summary>Backs <see cref="Healthy"/>. Written from every socket loop and poll at
    /// once, and read by the sync loop, so both sides go through <see cref="Volatile"/>:
    /// the one value the dead-man's switch reads must not sit unpublished in a core's
    /// store buffer.</summary>
    private bool _writeFailed;

    /// <summary>Latches <see cref="Healthy"/> false, forever. Called from every write
    /// path's catch, before it rethrows.</summary>
    private void RecordWriteFailure() => Volatile.Write(ref _writeFailed, true);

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
    /// question every reader of it actually asks. Comparison is against the immediate
    /// predecessor only, so a body that comes back after another one is filed again — the
    /// Archive still says when each state was observed.
    /// </para>
    /// <para>
    /// What a repeat leaves is a debug line, which is off in production, and the timestamp
    /// in <see cref="WritableProbeKey"/>. That is deliberate rather than a gap: the poll
    /// cadence is configuration, not something the provider told us, so "we asked again at
    /// 04:31 and the answer had not changed" is derivable from the interval and the next
    /// distinct snapshot. Logging it 1,440 times a day would move the noise rather than
    /// remove it, into the one log that is read for whether the sockets are alive.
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
        if (series is { } repeated && IsRepeat(repeated, fingerprint))
        {
            logger?.LogDebug("{Series}: byte-identical to the newest snapshot filed; not filed as {Key}",
                repeated.Name, key);
            await ProveWritableAsync(key, cancellationToken);
            return false;
        }

        try
        {
            await _files.WriteAsync(key, body, cancellationToken);
        }
        catch
        {
            RecordWriteFailure();
            throw;
        }

        if (series is { } filed)
        {
            lock (_dedupGate)
                _newestFiled[filed.Name] = fingerprint;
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
    /// One prober at a time. Every other write in this class is to a stamped key no other
    /// writer can name, so nothing here needed serialising before; this one is a fixed key
    /// written from the schedule poll and from every game's snapshot loop at once, and
    /// <see cref="FilesystemArchiveStore"/> writes through a <c>.part</c> path derived
    /// from the key. Two overlapping skips would collide on that file and one would throw
    /// — silencing the dead-man's switch and costing a poll cycle, over nothing.
    /// </summary>
    private readonly SemaphoreSlim _probeGate = new(1, 1);

    /// <summary>
    /// Puts the one write a skipped snapshot still owes the disk. Throws exactly as a
    /// failed snapshot write does: a working copy that has stopped accepting writes is a
    /// dead capture whichever write discovered it.
    /// </summary>
    private async Task ProveWritableAsync(string skippedKey, CancellationToken cancellationToken)
    {
        await _probeGate.WaitAsync(cancellationToken);
        try
        {
            await _files.WriteAsync(
                WritableProbeKey,
                Encoding.UTF8.GetBytes($"{DateTimeOffset.UtcNow:O} {skippedKey}\n"),
                cancellationToken);
        }
        catch
        {
            RecordWriteFailure();
            throw;
        }
        finally
        {
            _probeGate.Release();
        }
    }

    /// <summary>
    /// One succession of snapshots of the same subject: a directory of the Archive, and —
    /// where a subject is served a page at a time — which page of it.
    /// </summary>
    /// <param name="Directory">
    /// The key's directory: <c>rest/games</c>, <c>rest/boxscore/&lt;game&gt;</c>,
    /// <c>rest/standings/&lt;season&gt;</c>, <c>rest/activity/&lt;game&gt;</c>.
    /// </param>
    /// <param name="Page">
    /// The offset suffix a paged key carries (<c>-001000.json</c>), or empty. A game's
    /// tracking list and the schedule both file every page of every pass into one directory
    /// (<c>&lt;stamp&gt;-&lt;offset&gt;.json</c>), so without this the comparison would be
    /// against the previous *page* rather than against the same page of the previous pass:
    /// a multi-page list would never dedup at all, and a provider serving page one twice —
    /// the case <c>MaxTrackingPages</c> already guards against — would have its second page
    /// dropped, leaving a pass with a hole in it rather than a harmless repeat.
    /// </param>
    private readonly record struct SnapshotSeries(string Directory, string Page)
    {
        /// <summary>How the series is named in the bookkeeping. The separator cannot occur
        /// in a key, so two series can never collide on it.</summary>
        public string Name => Page.Length == 0 ? Directory : $"{Directory}|{Page}";
    }

    /// <summary>
    /// The series a snapshot belongs to, or null for a key that is not compared at all —
    /// everything outside <c>rest/</c>.
    /// </summary>
    private static SnapshotSeries? SeriesOf(string key)
    {
        if (!key.StartsWith("rest/", StringComparison.Ordinal))
            return null;

        var slash = key.LastIndexOf('/');
        if (slash <= 0)
            return null;

        // A stamp carries no dash (`yyyyMMddTHHmmss.ffffffZ`), so a dash in the file name
        // is the page suffix and nothing else.
        var name = key[(slash + 1)..];
        var dash = name.IndexOf('-', StringComparison.Ordinal);
        return new SnapshotSeries(key[..slash], dash < 0 ? "" : name[dash..]);
    }

    /// <summary>
    /// Whether this body is what the series already ends with. The first question asked
    /// about a series is answered from disk, so a capture restart does not file one
    /// duplicate per series on its first cycle.
    /// </summary>
    private bool IsRepeat(SnapshotSeries series, SnapshotFingerprint fingerprint)
    {
        SnapshotFingerprint? newest;
        lock (_dedupGate)
        {
            if (_newestFiled.TryGetValue(series.Name, out newest))
                return newest == fingerprint;
        }

        // Seeded outside the lock: it reads a whole boxscore off disk, and every other
        // series' first write of the process would otherwise queue behind it — worst on
        // the cold start where several games are live at once. A series has one writer, so
        // the worst a concurrent seed could do is read the same file twice.
        var seeded = NewestOnDisk(series);
        lock (_dedupGate)
        {
            if (!_newestFiled.TryGetValue(series.Name, out newest))
                _newestFiled[series.Name] = newest = seeded;

            return newest == fingerprint;
        }
    }

    /// <summary>
    /// The newest object already in a series in this working copy, or null if there is
    /// none. Keys sort oldest-to-newest (ADR-0003), so the newest is the last of them.
    /// </summary>
    private SnapshotFingerprint? NewestOnDisk(SnapshotSeries series)
    {
        var directory = ToPath(series.Directory);
        if (!Directory.Exists(directory))
            return null;

        // Enumeration inside the try as well as the read: it is lazy, so the directory is
        // walked where it is consumed below, and a directory this process cannot list
        // throws from there.
        string? newest = null;
        try
        {
            newest = Directory.EnumerateFiles(directory)
                .Where(path => IsObject(Path.GetFileName(path)))
                .Where(path => Path.GetFileName(path).EndsWith(series.Page, StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .LastOrDefault();

            return newest is null ? null : Fingerprint(File.ReadAllBytes(newest));
        }
        // Not `IOException` alone: a working copy with the wrong ownership or mode raises
        // UnauthorizedAccessException, which is not one, and letting it out of here would
        // drop the snapshot in hand instead of duplicating it — the exact inversion of
        // what this catch is for — while leaving Healthy unlatched and the dead-man's
        // switch reporting in.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable predecessor costs one duplicate object, not a capture: the
            // snapshot in hand still has to be filed, and this is the cheap half.
            logger?.LogWarning(ex, "{Series}: could not read {Path} to compare against",
                series.Name, newest ?? directory);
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
            }
            catch
            {
                RecordWriteFailure();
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
