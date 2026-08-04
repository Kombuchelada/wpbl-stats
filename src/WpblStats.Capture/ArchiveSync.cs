using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WpblStats.Core.Archive;

namespace WpblStats.Capture;

/// <summary>
/// Pushes the working copy into the bucket, continuously. The bucket is the canonical
/// Archive and droplet disk is a working copy (ADR-0003), so this is what makes the
/// site's freshness independent of any one machine.
/// </summary>
/// <remarks>
/// Local files are never touched: a failed upload is retried on the next cycle, forever,
/// and nothing is deleted or moved to mark it synced. What has been uploaded is recorded
/// beside the archive in a small ledger, so a restart re-uploads only what changed since;
/// losing that ledger costs bandwidth, never data.
/// </remarks>
public sealed class ArchiveSync(
    IArchiveWriter writer,
    WorkingCopy workingCopy,
    CaptureOptions options,
    Heartbeat heartbeat,
    ILogger<ArchiveSync> logger) : BackgroundService
{
    /// <summary>Size and modification time — enough to tell "already uploaded" from
    /// "grew since", without re-reading tens of megabytes to hash them.</summary>
    private readonly record struct FileStamp(long Length, long ModifiedTicks);

    private readonly Dictionary<string, FileStamp> _uploaded = [];
    private readonly Dictionary<string, FileStamp> _seen = [];
    private readonly Dictionary<string, DateTimeOffset> _uploadedAt = [];

    private string LedgerPath => Path.Combine(workingCopy.RootPath, ".capture-sync.json");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LoadLedger();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var (uploaded, failed) = await SyncCycleAsync(stoppingToken);
                if (uploaded > 0)
                {
                    SaveLedger();
                    logger.LogInformation("Synced {Uploaded} object(s) to the Archive bucket", uploaded);
                }

                // Only a clean cycle reports in. A cycle that failed to upload something
                // has not done its job, and the switch exists to notice exactly that.
                if (failed == 0)
                    await heartbeat.PingAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // Walking the working copy failed, or the ledger write did. Local bytes
                // are untouched either way, so the next cycle picks up where this left off.
                logger.LogError(ex, "Sync cycle failed; retrying in {SyncSeconds}s", options.SyncSeconds);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(options.SyncSeconds), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<(int Uploaded, int Failed)> SyncCycleAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        int uploaded = 0, failed = 0;

        foreach (var path in Directory.EnumerateFiles(workingCopy.RootPath, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var name = Path.GetFileName(path);
            // Half-written snapshots and capture's own bookkeeping are not Archive objects.
            if (name.StartsWith('.') || name.EndsWith(".part", StringComparison.Ordinal))
                continue;

            var key = Path.GetRelativePath(workingCopy.RootPath, path).Replace(Path.DirectorySeparatorChar, '/');
            var file = new FileInfo(path);
            // Stamped before the read, so a file that grows mid-upload compares unequal
            // next cycle and is uploaded again: erring towards a redundant upload, never
            // towards a key the bucket holds a truncated copy of.
            var stamp = new FileStamp(file.Length, file.LastWriteTimeUtc.Ticks);

            var settled = _seen.TryGetValue(key, out var previous) && previous == stamp;
            _seen[key] = stamp;

            if (_uploaded.TryGetValue(key, out var synced) && synced == stamp)
                continue;

            // A file still being appended to — a live game's frame log — syncs on the
            // slower cadence; one that has stopped changing goes up immediately.
            var due = !_uploadedAt.TryGetValue(key, out var last)
                || now - last >= TimeSpan.FromSeconds(options.LiveSyncSeconds);
            if (!settled && !due)
                continue;

            try
            {
                await writer.WriteAsync(key, await ReadSharedAsync(path, cancellationToken), cancellationToken);
                _uploaded[key] = stamp;
                _uploadedAt[key] = now;
                uploaded++;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Loud, and left alone: the local file stays exactly where it is and the
                // key stays out of the ledger, so every later cycle tries it again.
                logger.LogError(ex, "Failed to sync {Key}; will retry next cycle", key);
                failed++;
            }
        }

        return (uploaded, failed);
    }

    /// <summary>Reads a file that capture may be appending to right now.</summary>
    private static async Task<byte[]> ReadSharedAsync(string path, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    private void LoadLedger()
    {
        try
        {
            if (!File.Exists(LedgerPath))
                return;
            foreach (var (key, stamp) in JsonSerializer.Deserialize<Dictionary<string, FileStamp>>(
                         File.ReadAllText(LedgerPath)) ?? [])
                _uploaded[key] = stamp;

            logger.LogInformation("Sync ledger holds {Count} already-synced objects", _uploaded.Count);
        }
        catch (Exception ex)
        {
            // An unreadable ledger costs a full re-upload, which is wasteful and correct.
            logger.LogWarning(ex, "Could not read the sync ledger; re-syncing the working copy");
        }
    }

    private void SaveLedger()
    {
        var partial = LedgerPath + ".part";
        File.WriteAllText(partial, JsonSerializer.Serialize(_uploaded));
        File.Move(partial, LedgerPath, overwrite: true);
    }
}
