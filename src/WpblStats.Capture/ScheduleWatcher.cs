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
    private readonly Dictionary<string, (Task Task, CancellationTokenSource Stop)> _active = [];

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

        foreach (var gameId in wanted.Where(id => !_active.ContainsKey(id)))
        {
            var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var capture = new GameCapture(gameId, feed, workingCopy, options, logger);
            _active[gameId] = (capture.RunAsync(stop.Token), stop);
            logger.LogInformation("[{GameId}] capturing", gameId);
        }

        foreach (var gameId in _active.Keys.Where(id => !wanted.Contains(id)).ToList())
        {
            var (task, stop) = _active[gameId];
            _active.Remove(gameId);
            await stop.CancelAsync();
            await task;
            stop.Dispose();
            logger.LogInformation("[{GameId}] released", gameId);
        }

        if (_active.Count == 0)
            logger.LogInformation("No games to capture; next check in {PollSeconds}s", options.PollSeconds);
    }

    private async Task<HashSet<string>> WantedGamesAsync(CancellationToken stoppingToken)
    {
        var (status, body) = await feed.GetAsync("/v1/games", stoppingToken);
        if (status != 200)
        {
            logger.LogWarning("Schedule poll returned HTTP {Status}", status);
            return [.. _active.Keys];
        }

        // Archived before it is read: the snapshot is the artifact, the parse below only
        // steers sockets.
        await workingCopy.WriteSnapshotAsync(
            $"rest/games/{WorkingCopy.Stamp(DateTimeOffset.UtcNow)}.json", body, stoppingToken);

        if (options.Games.Count > 0)
            return [.. options.Games];

        // Same precedence as capture.py: --game wins over --all, and both bypass the
        // status filter entirely rather than widening it.
        if (options.CaptureAll)
            return [.. Schedule.Parse(body).Select(game => game.GameId)];

        var now = DateTimeOffset.UtcNow;
        return [.. Schedule.Parse(body).Where(game => Schedule.ShouldCapture(game, now)).Select(game => game.GameId)];
    }

    private async Task StopAllAsync()
    {
        logger.LogInformation("Shutting down {Count} capture(s)", _active.Count);
        foreach (var (task, stop) in _active.Values)
        {
            await stop.CancelAsync();
            await task;
            stop.Dispose();
        }
        _active.Clear();
    }
}
