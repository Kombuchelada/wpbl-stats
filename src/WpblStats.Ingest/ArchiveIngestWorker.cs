using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;
using WpblStats.Core.Presto;
using WpblStats.Data;

namespace WpblStats.Ingest;

/// <summary>
/// Ingests archived REST snapshots into Postgres. Each poll scans the archive's
/// <c>rest/games/</c> directory, then <c>rest/boxscore/</c> (boxscores need the game row
/// the games index creates), in filename (= capture timestamp) order so newer snapshots
/// win, and keeps polling for files the capture worker adds while running. Successfully
/// ingested files are recorded in a database ledger (<see cref="IngestedSnapshot"/>),
/// so a restart resumes where it left off instead of replaying the whole archive.
/// </summary>
public sealed class ArchiveIngestWorker(
    IServiceProvider services,
    IConfiguration configuration,
    ILogger<ArchiveIngestWorker> logger) : BackgroundService
{
    /// <summary>Ledger paths (relative to the archive root), cached for the poll loop.</summary>
    private readonly HashSet<string> _processed = [];

    private string _archiveRoot = "";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await WpblDatabase.MigrateAsync(services, stoppingToken);

        _archiveRoot = configuration["Archive:Root"] ?? "archive";
        var restDirectory = Path.Combine(_archiveRoot, "rest");
        var pollInterval = TimeSpan.FromSeconds(configuration.GetValue("Archive:PollSeconds", 60));

        await LoadLedgerAsync(stoppingToken);

        var caughtUp = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            var ingested = await IngestNewSnapshotsAsync(
                Path.Combine(restDirectory, "games"), SearchOption.TopDirectoryOnly,
                IngestGamesIndexSnapshotAsync, stoppingToken);
            // Boxscore snapshots sit one level deeper, in a directory per game.
            ingested += await IngestNewSnapshotsAsync(
                Path.Combine(restDirectory, "boxscore"), SearchOption.AllDirectories,
                IngestBoxscoreSnapshotAsync, stoppingToken);

            if (!caughtUp)
            {
                // Approximate by design: the capture worker keeps appending while we
                // catch up, so "caught up" means "drained everything the first scan saw".
                caughtUp = true;
                logger.LogInformation("Caught up with the archive: {Count} snapshots ingested on startup", ingested);
            }

            await Task.Delay(pollInterval, stoppingToken);
        }
    }

    private async Task LoadLedgerAsync(CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WpblDbContext>();
        foreach (var path in await db.IngestedSnapshots.Select(s => s.Path).ToListAsync(cancellationToken))
            _processed.Add(path);

        if (_processed.Count > 0)
            logger.LogInformation("Ledger holds {Count} already-ingested snapshots; skipping them", _processed.Count);
    }

    private async Task<int> IngestNewSnapshotsAsync(
        string directory,
        SearchOption searchOption,
        Func<string, CancellationToken, Task<string>> ingestFile,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(directory))
        {
            logger.LogWarning("Archive directory {Directory} does not exist yet", directory);
            return 0;
        }

        var pending = Directory.EnumerateFiles(directory, "*.json", searchOption)
            .Where(f => !_processed.Contains(LedgerPath(f)))
            .Order()
            .ToList();

        var ingested = 0;
        foreach (var file in pending)
        {
            try
            {
                var summary = await ingestFile(file, cancellationToken);
                // The ledger write shares the guard: if it fails, the file simply isn't
                // marked and next poll re-ingests it (idempotent) rather than the
                // exception killing the worker loop. It must not observe the stopping
                // token, though — a shutdown arriving between the ingest commit and the
                // mark would otherwise split them, and the restarted worker would replay
                // a file it already ingested.
                await MarkIngestedAsync(LedgerPath(file), CancellationToken.None);
                logger.LogInformation("Ingested {File} ({Summary})", Path.GetRelativePath(directory, file), summary);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Loud but non-fatal: a bad snapshot must not block newer ones. Not marking
                // it ingested means it retries every poll — transient failures self-heal
                // (including a boxscore arriving before its games index), and a genuinely
                // malformed file keeps failing loudly instead of aging out. Restarts don't
                // change this: only successes reach the ledger.
                logger.LogError(ex, "Failed to ingest {File}; will retry next poll", file);
                continue;
            }

            ingested++;
        }

        return ingested;
    }

    /// <summary>The file's ledger key: its path relative to the archive root.</summary>
    private string LedgerPath(string file) => Path.GetRelativePath(_archiveRoot, file);

    private async Task MarkIngestedAsync(string relativePath, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WpblDbContext>();
        db.IngestedSnapshots.Add(new IngestedSnapshot { Path = relativePath, IngestedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(cancellationToken);

        _processed.Add(relativePath);
    }

    private async Task<string> IngestGamesIndexSnapshotAsync(string file, CancellationToken cancellationToken)
    {
        var payload = GamesIndexPayload.Parse(await File.ReadAllTextAsync(file, cancellationToken));

        await using var scope = services.CreateAsyncScope();
        await new GamesIndexIngestor(scope.ServiceProvider.GetRequiredService<WpblDbContext>())
            .IngestAsync(payload, cancellationToken);

        return payload.SkippedGhostEntries == 0
            ? $"{payload.Games.Count} games"
            : $"{payload.Games.Count} games, {payload.SkippedGhostEntries} ghost entries skipped";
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
