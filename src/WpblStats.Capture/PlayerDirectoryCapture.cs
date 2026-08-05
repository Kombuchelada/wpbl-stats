using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace WpblStats.Capture;

/// <summary>
/// Captures the league's WordPress player directory — portraits, bios, hometowns — into
/// the Archive, once a day. Roster metadata changes on the scale of signings, not innings,
/// so it has nothing to do with the game poll loop and runs beside it on its own clock.
/// </summary>
/// <remarks>
/// The one background service here that contains its failures rather than taking the host
/// down with it, which is the opposite of the rule for game capture (ADR-0003). The reason
/// is what a failure costs: a missed frame is gone forever, while a missed player
/// directory is refetchable tomorrow — and dying loudly would drop every open game socket
/// to report that a marketing site was down. Stats ingestion must not depend on this
/// source at all (issue #33). ADR-0003 carries the amendment.
/// <para>
/// The first capture happens at startup rather than a day in. Capture restarts are a
/// deliberate, manually timed act (ADR-0003), so that costs the league's site one extra
/// request on the days we restart, and it means a fresh deployment has portraits within
/// the minute instead of tomorrow.
/// </para>
/// </remarks>
public sealed class PlayerDirectoryCapture(
    LeagueSite site,
    WorkingCopy workingCopy,
    CaptureOptions options,
    ILogger<PlayerDirectoryCapture> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromHours(options.PlayerDirectoryHours);
        if (interval <= TimeSpan.Zero)
        {
            logger.LogInformation("Player directory capture is off (Capture:PlayerDirectoryHours is not positive)");
            return;
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await CaptureAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Player directory capture failed; retrying in {Interval}", interval);
                }

                await Task.Delay(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Ordinary shutdown.
        }
    }

    /// <summary>
    /// Archives every page of the directory under one capture stamp, so a day's records
    /// stay together and in page order whatever the key listing does with them.
    /// </summary>
    private async Task CaptureAsync(CancellationToken cancellationToken)
    {
        var stamp = WorkingCopy.Stamp(DateTimeOffset.UtcNow);
        var page = 1;
        var totalPages = 1;

        while (page <= totalPages)
        {
            var (status, body, pages) = await site.GetPlayerDirectoryPageAsync(page, cancellationToken);
            if (status != 200)
            {
                // Not archived: an error body under this prefix is not a snapshot of the
                // directory, and ingest would fail on it every poll from now on. The
                // pages already written stay — they are real snapshots of real records —
                // so the warning says how much of the day landed, because the stamp they
                // share otherwise reads as a complete capture.
                logger.LogWarning(
                    "Player directory page {Page} returned HTTP {Status}; archived {Archived} page(s) under {Stamp}",
                    page, status, page - 1, stamp);
                return;
            }

            totalPages = pages;
            await workingCopy.WriteSnapshotAsync(SnapshotKey(stamp, page), body, cancellationToken);
            page++;
        }

        logger.LogInformation("Captured {Pages} page(s) of the player directory", totalPages);
    }

    /// <summary>
    /// The Archive key for one page. Zero-padded so page 10 sorts after page 2, and under
    /// its own <c>wp/</c> prefix because this is a different provider from the stats feed
    /// (the key shape is an interface — ADR-0003).
    /// </summary>
    public static string SnapshotKey(string stamp, int page) => $"wp/players/{stamp}-p{page:D2}.json";
}
