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
    }

    private async Task<Dictionary<string, CaptureIntent>> WantedGamesAsync(CancellationToken stoppingToken)
    {
        var (status, body) = await feed.GetAsync("/v1/games", stoppingToken);
        if (status != 200)
        {
            logger.LogWarning("Schedule poll returned HTTP {Status}", status);
            // A poll capture could not make never changes its mind about anything: every
            // running capture carries on exactly as it is.
            return _active.ToDictionary(active => active.Key, active => active.Value.Intent);
        }

        // Archived before it is read: the snapshot is the artifact, the parse below only
        // steers sockets.
        await workingCopy.WriteSnapshotAsync(
            $"rest/games/{WorkingCopy.Stamp(DateTimeOffset.UtcNow)}.json", body, stoppingToken);

        // Same precedence as capture.py: --game wins over --all, and both bypass the
        // status filter entirely rather than widening it. Both capture at a live game's
        // cadence — they exist to watch something closely, whatever the schedule says.
        if (options.Games.Count > 0)
            return Intents(options.Games.Select(gameId => (gameId, CaptureIntent.Live)));

        if (options.CaptureAll)
            return Intents(Schedule.Parse(body).Select(game => (game.GameId, CaptureIntent.Live)));

        var now = DateTimeOffset.UtcNow;
        var reconciliationWindow = TimeSpan.FromDays(options.ReconciliationDays);
        return Intents(Schedule.Parse(body)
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
