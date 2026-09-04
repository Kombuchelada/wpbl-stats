using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace WpblStats.Capture;

/// <summary>
/// The supervisor: polls the schedule, archives every poll verbatim, and keeps exactly
/// one <see cref="GameCapture"/> running for each game worth listening to.
/// </summary>
/// <remarks>
/// Unlike ingest, this does not contain failures forever and carry on: capture is
/// irreplaceable, so a loop that cannot do its job should die loudly and let the
/// container restart it rather than sit there looking alive (ADR-0003). Poll failures are
/// retried — the provider having a bad minute is ordinary — but nothing here quietly
/// swallows a broken capture.
/// </remarks>
public sealed class ScheduleWatcher(
    PrestoFeed feed,
    WorkingCopy workingCopy,
    CaptureOptions options,
    ILogger<ScheduleWatcher> logger) : BackgroundService
{
    /// <summary>A capture that is running: what it is doing, and the handle for stopping
    /// it. The intent is held here because it is what a poll compares against — a game
    /// that changes footing is a stop and a start, not an adjustment.</summary>
    private sealed record ActiveCapture(Task Task, CancellationTokenSource Stop, CaptureIntent Intent);

    private readonly Dictionary<string, ActiveCapture> _active = [];

    /// <summary>The seasons the last readable schedule mentioned — whose standings tables
    /// are captured. Empty until the first poll that got a schedule.</summary>
    private IReadOnlyList<string> _seasons = [];

    /// <summary>When the standings tables were last archived, for the cadence gate.</summary>
    private DateTimeOffset _standingsCapturedAt = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Capturing {BaseUrl} into {WorkingCopy}", options.BaseUrl, workingCopy.RootPath);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await PollAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    // A failed poll costs one cycle: the sockets already open keep
                    // recording throughout, which is the part that cannot be redone.
                    logger.LogError(ex, "Schedule poll failed; retrying in {PollSeconds}s", options.PollSeconds);
                }

                await Task.Delay(TimeSpan.FromSeconds(options.PollSeconds), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Ordinary shutdown.
        }
        finally
        {
            await StopAllAsync();
        }
    }

    private async Task PollAsync(CancellationToken stoppingToken)
    {
        var wanted = await WantedGamesAsync(stoppingToken);

        // Releases come first, so a game whose intent changed — live until the grace
        // period ran out, watched for reconciliation after it — is picked back up in the
        // same poll rather than the next one.
        foreach (var (gameId, active) in _active.ToList())
        {
            if (wanted.TryGetValue(gameId, out var wantedNow) && wantedNow == active.Intent)
                continue;

            _active.Remove(gameId);
            await active.Stop.CancelAsync();
            await active.Task;
            active.Stop.Dispose();
            logger.LogInformation("[{GameId}] released", gameId);
        }

        foreach (var (gameId, intent) in wanted.Where(game => !_active.ContainsKey(game.Key)))
        {
            var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var capture = new GameCapture(gameId, intent, feed, workingCopy, options, logger);
            _active[gameId] = new ActiveCapture(capture.RunAsync(stop.Token), stop, intent);
            logger.LogInformation("[{GameId}] capturing ({Intent})", gameId, intent);
        }

        if (_active.Count == 0)
            logger.LogInformation("No games to capture; next check in {PollSeconds}s", options.PollSeconds);

        // Last, and contained: the standings table is derived from games that are being
        // recorded anyway, so a provider having a bad minute with it must not cost this
        // poll its socket management — which is the part that cannot be redone.
        try
        {
            await CaptureStandingsAsync(stoppingToken);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Standings capture failed; retrying on a later poll");
        }
    }

    /// <summary>
    /// Archives each season's published standings, on its own cadence rather than the
    /// poll's. The table only moves when a game goes final, so a minute-by-minute copy of
    /// it would be the same 2 KB filed a thousand times a day.
    /// </summary>
    private async Task CaptureStandingsAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(options.StandingsSeconds);
        if (interval <= TimeSpan.Zero || _seasons.Count == 0)
            return;

        var now = DateTimeOffset.UtcNow;
        if (now - _standingsCapturedAt < interval)
            return;

        // One stamp for every season captured in this cycle, so they file together.
        var stamp = WorkingCopy.Stamp(now);
        foreach (var seasonId in _seasons)
        {
            var (status, body) = await feed.GetAsync($"/v1/seasons/{seasonId}/standings", stoppingToken);
            if (status != 200)
            {
                // Not archived: an error body under this prefix is not a standings table,
                // and ingest would fail on it every poll from now on.
                logger.LogWarning("Standings for season {SeasonId} returned HTTP {Status}", seasonId, status);
                continue;
            }

            await workingCopy.WriteSnapshotAsync(
                $"rest/standings/{seasonId}/{stamp}.json", body, stoppingToken);
        }

        // Stamped even if a season failed: the retry is the next interval, not the next
        // poll, and a season that 404s forever must not pin this to every cycle.
        _standingsCapturedAt = now;
    }

    /// <summary>How many schedule entries to ask for at once. The endpoint honours
    /// <c>limit</c> and a whole season is 58 entries, so a poll costs one request that
    /// carries the season and one that comes back empty behind it.</summary>
    private const int SchedulePageSize = 1000;

    /// <summary>
    /// The page <c>/v1/games</c> serves when nothing tells it otherwise: 50 entries. It is
    /// the threshold rather than <see cref="SchedulePageSize"/> because it is the smallest
    /// page the provider has ever been observed to choose for itself, so a page at least
    /// this full is never evidence that the schedule ended — whatever <c>limit</c> asked
    /// for, and whether or not the provider honoured it.
    /// </summary>
    /// <remarks>
    /// This is the whole of the fix for the truncation that shipped: the call went out with
    /// no paging at all, took the provider's default 50 for the season, and everything
    /// downstream stopped hearing about the games past it (api-recon caveat 48). Asking for
    /// 1000 and stopping on the first page short of 1000 would fix today's feed and re-break
    /// the day the provider caps <c>limit</c> at its own page again, silently, exactly as
    /// before. Stopping short of the provider's own page cannot: the only page that ends the
    /// walk is one smaller than any the provider serves unasked.
    /// </remarks>
    private const int ProviderSchedulePage = 50;

    /// <summary>
    /// A bound on paging, so a provider that ignored <c>offset</c> and served page one
    /// forever would cost a cycle rather than the container. Twenty pages is 20,000 entries
    /// at the size asked for and 1,000 at the provider's own — some hundreds of seasons
    /// either way.
    /// </summary>
    private const int MaxSchedulePages = 20;

    /// <summary>
    /// The whole schedule, page by page, each page archived as it arrives — or null when a
    /// page could not be read, which is not the same as a schedule with nothing in it.
    /// </summary>
    /// <remarks>
    /// A page capture could not read ends the walk rather than shortening it: half a
    /// schedule is worse than none here, because the games past the failure would read as
    /// gone and their sockets would be released on the strength of a request that failed.
    /// The pages that did arrive are archived either way — they are things the provider
    /// said, and what is done with them afterwards is not capture's business (ADR-0003).
    /// </remarks>
    private async Task<IReadOnlyList<ScheduledGame>?> ScheduleAsync(CancellationToken stoppingToken)
    {
        // One stamp for every page of one poll, so the pages of a schedule file together
        // and a reader can tell them from the next poll's. Same shape as a game's tracking
        // list, and the working copy already reads the offset suffix as naming a page — so
        // each page dedups against the same page of the previous poll rather than against
        // the page before it (#57).
        var stamp = WorkingCopy.Stamp(DateTimeOffset.UtcNow);
        var scheduled = new List<ScheduledGame>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var offset = 0;

        for (var page = 0; page < MaxSchedulePages; page++)
        {
            var (status, body) = await feed.GetAsync(
                $"/v1/games?limit={SchedulePageSize}&offset={offset}", stoppingToken);
            if (status != 200)
            {
                logger.LogWarning("Schedule poll returned HTTP {Status} at offset {Offset}", status, offset);
                return null;
            }

            // Archived before it is read: the snapshot is the artifact, and the parse below
            // only steers sockets and decides whether to ask for another page.
            await workingCopy.WriteSnapshotAsync($"rest/games/{stamp}-{offset:D6}.json", body, stoppingToken);

            var served = Schedule.EntryCount(body);
            var added = 0;
            foreach (var game in Schedule.Parse(body))
            {
                if (seen.Add(game.GameId))
                {
                    scheduled.Add(game);
                    added++;
                }
            }

            if (served < ProviderSchedulePage)
                return scheduled;

            if (added == 0)
            {
                // A full page holding nothing new is a provider serving the same page
                // whatever `offset` asks for. Said out loud rather than paged past, because
                // another nineteen requests would say the same thing — and because a
                // schedule that stops growing is precisely the failure this walk exists to
                // stop happening in silence.
                logger.LogWarning(
                    "Schedule page at offset {Offset} was full and held nothing the pages before it did not; "
                    + "stopping at {Count} games", offset, scheduled.Count);
                return scheduled;
            }

            // By what arrived rather than by what was asked for: the provider decides how
            // big a page is, and an offset stepped by anything else would skip or repeat.
            offset += served;
        }

        logger.LogWarning(
            "Schedule was still a full page after {Pages} pages; capturing the {Count} games read so far",
            MaxSchedulePages, scheduled.Count);
        return scheduled;
    }

    private async Task<Dictionary<string, CaptureIntent>> WantedGamesAsync(CancellationToken stoppingToken)
    {
        if (await ScheduleAsync(stoppingToken) is not { } scheduled)
        {
            // A poll capture could not make never changes its mind about anything: every
            // running capture carries on exactly as it is.
            return _active.ToDictionary(active => active.Key, active => active.Value.Intent);
        }

        // Read from the schedule whatever the override modes below decide about sockets:
        // which seasons exist is a fact about the feed, not about what we listen to.
        _seasons = Schedule.SeasonIds(scheduled);

        // Same precedence as capture.py: --game wins over --all, and both bypass the
        // status filter entirely rather than widening it. Both capture at a live game's
        // cadence — they exist to watch something closely, whatever the schedule says.
        if (options.Games.Count > 0)
            return Intents(options.Games.Select(gameId => (gameId, CaptureIntent.Live)));

        if (options.CaptureAll)
            return Intents(scheduled.Select(game => (game.GameId, CaptureIntent.Live)));

        var now = DateTimeOffset.UtcNow;
        var reconciliationWindow = TimeSpan.FromDays(options.ReconciliationDays);
        return Intents(scheduled
            .Select(game => (game.GameId, Intent: Schedule.IntentFor(game, now, reconciliationWindow)))
            .Where(game => game.Intent != CaptureIntent.None));
    }

    /// <summary>
    /// One capture per game id, first listing wins. A game listed twice is not something
    /// this feed has ever done, and a poll that threw over it would take capture off the
    /// air until the provider stopped doing it — the same reason the schedule parse
    /// tolerates rather than rejects.
    /// </summary>
    private static Dictionary<string, CaptureIntent> Intents(
        IEnumerable<(string GameId, CaptureIntent Intent)> games) =>
        games.DistinctBy(game => game.GameId).ToDictionary(game => game.GameId, game => game.Intent);

    private async Task StopAllAsync()
    {
        logger.LogInformation("Shutting down {Count} capture(s)", _active.Count);
        foreach (var active in _active.Values)
        {
            await active.Stop.CancelAsync();
            await active.Task;
            active.Stop.Dispose();
        }
        _active.Clear();
    }
}
