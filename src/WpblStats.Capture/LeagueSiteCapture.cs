using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace WpblStats.Capture;

/// <summary>
/// Captures the league's WordPress records — players, venues, teams, game types and games
/// — into the Archive, once a day. All five change on the scale of signings, schedule
/// edits and a taxonomy term being retagged, not innings, so this has nothing to do with
/// the game poll loop and runs beside it on its own clock.
/// </summary>
/// <remarks>
/// The one background service here that contains its failures rather than taking the host
/// down with it, which is the opposite of the rule for game capture (ADR-0003). The reason
/// is what a failure costs: a missed frame is gone forever, while a missed league record
/// is refetchable tomorrow — and dying loudly would drop every open game socket to report
/// that a marketing site was down. Stats ingestion must not depend on this source at all
/// (issue #33). ADR-0003 carries the amendment.
/// <para>
/// Containment runs per collection as well as per cycle: a collection that 404s or changes
/// shape must not cost the other four their day's capture, because they are five
/// independent collections that happen to share a host and a cadence (issue #76).
/// </para>
/// <para>
/// The first capture happens at startup rather than a day in. Capture restarts are a
/// deliberate, manually timed act (ADR-0003), so that costs the league's site five extra
/// requests on the days we restart, and it means a fresh deployment has portraits and
/// venues within the minute instead of tomorrow.
/// </para>
/// </remarks>
public sealed class LeagueSiteCapture(
    LeagueSite site,
    WorkingCopy workingCopy,
    CaptureOptions options,
    ILogger<LeagueSiteCapture> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromHours(options.LeagueRecordHours);
        if (interval <= TimeSpan.Zero)
        {
            logger.LogInformation("League site capture is off (Capture:LeagueRecordHours is not positive)");
            return;
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // One stamp for the whole cycle, so a day's five collections are a day's
                // five collections however the key listing sorts them.
                var stamp = WorkingCopy.Stamp(DateTimeOffset.UtcNow);
                foreach (var collection in LeagueCollection.All)
                {
                    try
                    {
                        await CaptureAsync(collection, stamp, stoppingToken);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogError(
                            ex, "Capturing {Collection} failed; retrying in {Interval}",
                            collection.RestBase, interval);
                    }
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
    /// Archives every page of one collection, so its records stay together and in page
    /// order whatever the key listing does with them.
    /// </summary>
    private async Task CaptureAsync(
        LeagueCollection collection, string stamp, CancellationToken cancellationToken)
    {
        var page = 1;
        var totalPages = 1;

        while (page <= totalPages)
        {
            var (status, body, pages) = await site.GetCollectionPageAsync(
                collection.RestBase, page, cancellationToken);
            if (status != 200)
            {
                // Not archived: an error body under this prefix is not a snapshot of the
                // collection, and ingest would fail on it every poll from now on. The
                // pages already written stay — they are real snapshots of real records —
                // so the warning says how much of the day landed, because the stamp they
                // share otherwise reads as a complete capture.
                logger.LogWarning(
                    "{Collection} page {Page} returned HTTP {Status}; archived {Archived} page(s) under {Stamp}",
                    collection.RestBase, page, status, page - 1, stamp);
                return;
            }

            totalPages = pages;
            await workingCopy.WriteSnapshotAsync(
                collection.SnapshotKey(stamp, page), body, cancellationToken);
            page++;
        }

        logger.LogInformation("Captured {Pages} page(s) of {Collection}", totalPages, collection.RestBase);
    }
}
