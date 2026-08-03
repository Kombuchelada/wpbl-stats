using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Presto;
using WpblStats.Data;

namespace WpblStats.Ingest;

/// <summary>
/// Ingests archived REST snapshots into Postgres. Each poll scans the archive's
/// <c>rest/games/</c> directory, then <c>rest/boxscore/</c> (boxscores need the game row
/// the games index creates), in filename (= capture timestamp) order so newer snapshots
/// win, and keeps polling for files the capture worker adds while running. Upserts are
/// idempotent, so re-ingesting after a restart is harmless.
/// </summary>
public sealed class ArchiveIngestWorker(
    IServiceProvider services,
    IConfiguration configuration,
    ILogger<ArchiveIngestWorker> logger) : BackgroundService
{
    private readonly HashSet<string> _processed = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await WpblDatabase.MigrateAsync(services, stoppingToken);

        var restDirectory = Path.Combine(configuration["Archive:Root"] ?? "archive", "rest");
        var pollInterval = TimeSpan.FromSeconds(configuration.GetValue("Archive:PollSeconds", 60));

        while (!stoppingToken.IsCancellationRequested)
        {
            await IngestNewSnapshotsAsync(
                Path.Combine(restDirectory, "games"), SearchOption.TopDirectoryOnly,
                IngestGamesIndexSnapshotAsync, stoppingToken);
            // Boxscore snapshots sit one level deeper, in a directory per game.
            await IngestNewSnapshotsAsync(
                Path.Combine(restDirectory, "boxscore"), SearchOption.AllDirectories,
                IngestBoxscoreSnapshotAsync, stoppingToken);
            await Task.Delay(pollInterval, stoppingToken);
        }
    }

    private async Task IngestNewSnapshotsAsync(
        string directory,
        SearchOption searchOption,
        Func<string, CancellationToken, Task<string>> ingestFile,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(directory))
        {
            logger.LogWarning("Archive directory {Directory} does not exist yet", directory);
            return;
        }

        var pending = Directory.EnumerateFiles(directory, "*.json", searchOption)
            .Where(f => !_processed.Contains(f))
            .Order()
            .ToList();

        foreach (var file in pending)
        {
            try
            {
                var summary = await ingestFile(file, cancellationToken);
                logger.LogInformation("Ingested {File} ({Summary})", Path.GetRelativePath(directory, file), summary);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Loud but non-fatal: a bad snapshot must not block newer ones. Not marking
                // it processed means it retries every poll — transient failures self-heal
                // (including a boxscore arriving before its games index), and a genuinely
                // malformed file keeps failing loudly instead of aging out.
                logger.LogError(ex, "Failed to ingest {File}; will retry next poll", file);
                continue;
            }

            _processed.Add(file);
        }
    }

    private async Task<string> IngestGamesIndexSnapshotAsync(string file, CancellationToken cancellationToken)
    {
        var payload = GamesIndexPayload.Parse(await File.ReadAllTextAsync(file, cancellationToken));

        await using var scope = services.CreateAsyncScope();
        await new GamesIndexIngestor(scope.ServiceProvider.GetRequiredService<WpblDbContext>())
            .IngestAsync(payload, cancellationToken);

        return $"{payload.Games.Count} games";
    }

    private async Task<string> IngestBoxscoreSnapshotAsync(string file, CancellationToken cancellationToken)
    {
        var payload = BoxscorePayload.Parse(await File.ReadAllTextAsync(file, cancellationToken));

        await using var scope = services.CreateAsyncScope();
        await new BoxscoreIngestor(
                scope.ServiceProvider.GetRequiredService<WpblDbContext>(),
                scope.ServiceProvider.GetRequiredService<ILogger<BoxscoreIngestor>>())
            .IngestAsync(payload, cancellationToken);

        return $"game {payload.GameId}";
    }
}
