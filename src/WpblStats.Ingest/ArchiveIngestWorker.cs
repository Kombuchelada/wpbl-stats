using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Presto;
using WpblStats.Data;

namespace WpblStats.Ingest;

/// <summary>
/// Ingests archived games-index snapshots into Postgres. Scans the archive's
/// <c>rest/games/</c> directory in filename (= capture timestamp) order so newer
/// snapshots win, and keeps polling for files the capture worker adds while running.
/// Upserts are idempotent, so re-ingesting after a restart is harmless.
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

        var gamesDirectory = Path.Combine(
            configuration["Archive:Root"] ?? "archive", "rest", "games");
        var pollInterval = TimeSpan.FromSeconds(configuration.GetValue("Archive:PollSeconds", 60));

        while (!stoppingToken.IsCancellationRequested)
        {
            await IngestNewSnapshotsAsync(gamesDirectory, stoppingToken);
            await Task.Delay(pollInterval, stoppingToken);
        }
    }

    private async Task IngestNewSnapshotsAsync(string gamesDirectory, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(gamesDirectory))
        {
            logger.LogWarning("Archive games directory {Directory} does not exist yet", gamesDirectory);
            return;
        }

        var pending = Directory.EnumerateFiles(gamesDirectory, "*.json")
            .Where(f => !_processed.Contains(f))
            .Order()
            .ToList();

        foreach (var file in pending)
        {
            try
            {
                var payload = GamesIndexPayload.Parse(await File.ReadAllTextAsync(file, cancellationToken));

                await using var scope = services.CreateAsyncScope();
                var ingestor = new GamesIndexIngestor(scope.ServiceProvider.GetRequiredService<WpblDbContext>());
                await ingestor.IngestAsync(payload, cancellationToken);

                logger.LogInformation("Ingested {File} ({Count} games)", Path.GetFileName(file), payload.Games.Count);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Loud but non-fatal: a bad snapshot must not block newer ones. Not marking
                // it processed means it retries every poll — transient failures self-heal,
                // and a genuinely malformed file keeps failing loudly instead of aging out.
                logger.LogError(ex, "Failed to ingest {File}; will retry next poll", file);
                continue;
            }

            _processed.Add(file);
        }
    }
}
