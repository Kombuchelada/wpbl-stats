using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WpblStats.Data;
using WpblStats.Ingest;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The ingest worker's processed-file ledger survives restarts: an already-ingested
/// snapshot is never re-read, while a snapshot that failed keeps retrying and fresh
/// files keep flowing (issue #13).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class IngestLedgerTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Restart_SkipsIngestedSnapshots_ButIngestsFreshOnes()
    {
        var (connectionString, archiveRoot, gamesDirectory) = await CreateArchiveAsync();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(gamesDirectory, "a.json"), Snapshot("game1"));
            await RunWorkerAsync(connectionString, archiveRoot,
                async db => await db.Games.AnyAsync(g => g.ProviderId == "game1"));

            // The archive is append-only in production; rewriting a.json plants a
            // tripwire — if the restarted worker re-reads it, game2 appears.
            await File.WriteAllTextAsync(Path.Combine(gamesDirectory, "a.json"), Snapshot("game1", "game2"));
            await File.WriteAllTextAsync(Path.Combine(gamesDirectory, "b.json"), Snapshot("game3"));
            await RunWorkerAsync(connectionString, archiveRoot,
                async db => await db.Games.AnyAsync(g => g.ProviderId == "game3"));

            await using var db = CreateDbContext(connectionString);
            Assert.False(await db.Games.AnyAsync(g => g.ProviderId == "game2"),
                "a.json was re-ingested after restart despite being in the ledger");
        }
        finally
        {
            Directory.Delete(archiveRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Restart_StillRetriesSnapshotsThatFailed()
    {
        var (connectionString, archiveRoot, gamesDirectory) = await CreateArchiveAsync();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(gamesDirectory, "a.json"), Snapshot("game1"));
            await File.WriteAllTextAsync(Path.Combine(gamesDirectory, "b.json"), "{malformed");
            await RunWorkerAsync(connectionString, archiveRoot,
                async db => await db.Games.AnyAsync(g => g.ProviderId == "game1"));

            // The malformed file never made the ledger, so once its content is fixed
            // (standing in for a transient failure) a restarted worker ingests it.
            await File.WriteAllTextAsync(Path.Combine(gamesDirectory, "b.json"), Snapshot("game2"));
            await RunWorkerAsync(connectionString, archiveRoot,
                async db => await db.Games.AnyAsync(g => g.ProviderId == "game2"));
        }
        finally
        {
            Directory.Delete(archiveRoot, recursive: true);
        }
    }

    private async Task<(string ConnectionString, string ArchiveRoot, string GamesDirectory)> CreateArchiveAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var archiveRoot = Directory.CreateTempSubdirectory("wpbl-archive-").FullName;
        var gamesDirectory = Path.Combine(archiveRoot, "rest", "games");
        Directory.CreateDirectory(gamesDirectory);
        return (connectionString, archiveRoot, gamesDirectory);
    }

    /// <summary>Runs a fresh worker instance until the condition holds, then stops it.</summary>
    private static async Task RunWorkerAsync(
        string connectionString, string archiveRoot, Func<WpblDbContext, Task<bool>> condition)
    {
        var services = new ServiceCollection()
            .AddLogging()
            .AddDbContext<WpblDbContext>(options => options.UseNpgsql(connectionString))
            .BuildServiceProvider();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Archive:Root"] = archiveRoot,
            ["Archive:PollSeconds"] = "1",
        }).Build();

        var worker = new ArchiveIngestWorker(services, configuration, NullLogger<ArchiveIngestWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            var options = new DbContextOptionsBuilder<WpblDbContext>().UseNpgsql(connectionString).Options;
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (true)
            {
                try
                {
                    await using var db = new WpblDbContext(options);
                    if (await condition(db))
                        return;
                }
                catch when (DateTime.UtcNow < deadline)
                {
                    // The schema may not exist yet — the worker applies migrations on start.
                }

                Assert.True(DateTime.UtcNow < deadline, "Condition not met within 30 seconds");
                await Task.Delay(250);
            }
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private static WpblDbContext CreateDbContext(string connectionString) =>
        new(new DbContextOptionsBuilder<WpblDbContext>().UseNpgsql(connectionString).Options);

    /// <summary>A minimal but parseable games-index snapshot holding the given games.</summary>
    private static string Snapshot(params string[] gameIds)
    {
        var games = gameIds.Select(id => $$"""
            {
              "game_id": "{{id}}",
              "season_id": "season1",
              "home_team_id": "teamH",
              "away_team_id": "teamA",
              "home_team_name": "Home",
              "away_team_name": "Away",
              "game_type": "regular",
              "counts_in_standings": true,
              "status": "Not Started",
              "scheduled_start": "2026-08-04T23:30:00Z",
              "updated_at": "2026-08-03T12:00:00Z",
              "state": { "home_score": 0, "away_score": 0 }
            }
            """);
        return $$"""{ "games": [ {{string.Join(",", games)}} ] }""";
    }
}
