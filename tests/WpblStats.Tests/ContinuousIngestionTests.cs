using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WpblStats.Data;
using WpblStats.Ingest;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class ContinuousIngestionTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string GameId = "qk2oug9ikob2a1hl";
    private const string EarlyBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T004813Z.json";
    private const string FinalBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    [Fact]
    public async Task Worker_IngestsArchiveFilesAsTheyArrive_WithoutIntervention()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var archiveRoot = Directory.CreateTempSubdirectory("wpbl-archive-").FullName;
        Directory.CreateDirectory(Path.Combine(archiveRoot, "rest", "games"));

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
            // The capture tooling drops a games index; a cycle picks it up.
            CopyFixture(GamesSnapshot, Path.Combine(archiveRoot, "rest", "games", "a.json"));
            await WaitForAsync(connectionString, async db => await db.Games.CountAsync() == 32);

            // A boxscore lands later, in its per-game directory; a later cycle ingests
            // it and the derived stats follow without any manual step.
            Directory.CreateDirectory(Path.Combine(archiveRoot, "rest", "boxscore", GameId));
            CopyFixture(FinalBoxscore, Path.Combine(archiveRoot, "rest", "boxscore", GameId, "b.json"));
            await WaitForAsync(connectionString, async db => await db.SeasonBattingLines.AnyAsync());
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
            Directory.Delete(archiveRoot, recursive: true);
        }
    }

    [Fact]
    public async Task SupersededThenCorrectedSnapshots_ConvergeToACleanIngestsOutput()
    {
        await using var corrected = await SiteHarness.StartAsync(postgres);
        await corrected.IngestGamesIndexAsync(GamesSnapshot);
        await corrected.IngestBoxscoreAsync(EarlyBoxscore);
        await corrected.IngestBoxscoreAsync(FinalBoxscore);

        await using var clean = await SiteHarness.StartAsync(postgres);
        await clean.IngestGamesIndexAsync(GamesSnapshot);
        await clean.IngestBoxscoreAsync(FinalBoxscore);

        foreach (var path in new[] { "/", $"/games/{GameId}", "/leaders/batting?players=all", "/leaders/pitching?players=all", $"/players/v3d0akr1chosb9hc" })
            Assert.Equal(await clean.GetPageAsync(path), await corrected.GetPageAsync(path));
    }

    [Fact]
    public async Task Pages_StayCachedThroughNoChangeCycles_AndRefreshWhenDataChanges()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(EarlyBoxscore);

        var path = $"/games/{GameId}";

        // First request renders; the second is served from the output cache.
        await site.GetAsync(path);
        var cached = await site.GetAsync(path);
        Assert.NotNull(cached.Headers.Age);

        // Re-ingesting the same snapshot changes nothing, so the cache stays warm.
        await site.IngestBoxscoreAsync(EarlyBoxscore);
        var stillCached = await site.GetAsync(path);
        Assert.NotNull(stillCached.Headers.Age);

        // A data-changing ingest invalidates: the next response is a fresh render with
        // the new content.
        await site.IngestBoxscoreAsync(FinalBoxscore);
        var refreshed = await site.GetAsync(path);
        Assert.Null(refreshed.Headers.Age);
        Assert.Contains("data-play-sequence=\"102\"", await refreshed.Content.ReadAsStringAsync());
    }

    private static void CopyFixture(string fixtureFileName, string destination) =>
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureFileName), destination);

    private static async Task WaitForAsync(string connectionString, Func<WpblDbContext, Task<bool>> condition)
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
}
