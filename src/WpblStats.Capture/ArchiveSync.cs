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

    /// <summary>What the sync knows about one key: how it looked last cycle, what was
    /// last uploaded, and when. Kept together because every decision below reads all
    /// three, and they must never disagree about which key they describe.</summary>
    private sealed record SyncState
    {
        public FileStamp? Seen { get; set; }

        public FileStamp? Uploaded { get; set; }

        public DateTimeOffset? UploadedAt { get; set; }
    }

    private readonly Dictionary<string, SyncState> _state = [];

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

                // Only a clean write/sync cycle reports in: a failed upload, or a working
                // copy that could not be written to at all, is exactly what the switch
                // exists to notice. A failed upload is retried, so the switch comes back on
                // its own once the bucket does; a failed *write* latches Healthy false for
                // the life of the process (#86), so that half stays quiet until capture is
                // restarted. What the switch still cannot see is a socket that is open but
                // silent — a live game with nothing arriving looks like a quiet cycle.
                if (failed == 0 && workingCopy.Healthy)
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

        foreach (var (key, file) in workingCopy.EnumerateObjects())
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Stamped before the read, so a file that grows mid-upload compares unequal
            // next cycle and is uploaded again: erring towards a redundant upload, never
            // towards a key the bucket holds a truncated copy of.
            var stamp = new FileStamp(file.Length, file.LastWriteTimeUtc.Ticks);
            if (!_state.TryGetValue(key, out var state))
                _state[key] = state = new SyncState();

            var settled = state.Seen == stamp;
            state.Seen = stamp;

            if (state.Uploaded == stamp)
                continue;

            // A file still being appended to — a live game's frame log — syncs on the
            // slower cadence; one that has stopped changing goes up immediately.
            var due = state.UploadedAt is not { } last
                || now - last >= TimeSpan.FromSeconds(options.LiveSyncSeconds);
            if (!settled && !due)
                continue;

            try
            {
                await writer.WriteAsync(key, await ReadSharedAsync(key, cancellationToken), cancellationToken);
                state.Uploaded = stamp;
                state.UploadedAt = now;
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

    /// <summary>Reads an object that capture may be appending to right now.</summary>
    private async Task<byte[]> ReadSharedAsync(string key, CancellationToken cancellationToken)
    {
        await using var file = workingCopy.OpenRead(key);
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
                _state[key] = new SyncState { Uploaded = stamp };

            logger.LogInformation("Sync ledger holds {Count} already-synced objects", _state.Count);
        }
        catch (Exception ex)
        {
            // An unreadable ledger costs a full re-upload, which is wasteful and correct.
            logger.LogWarning(ex, "Could not read the sync ledger; re-syncing the working copy");
        }
    }

    private void SaveLedger()
    {
        var uploaded = _state
            .Where(entry => entry.Value.Uploaded is not null)
            .ToDictionary(entry => entry.Key, entry => entry.Value.Uploaded!.Value);

        var partial = LedgerPath + ".part";
        File.WriteAllText(partial, JsonSerializer.Serialize(uploaded));
        File.Move(partial, LedgerPath, overwrite: true);
    }
}
