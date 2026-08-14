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
    public async Task Site_IngestsArchivedSnapshotsAsTheyArrive_WithoutIntervention()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        // Capture drops a games index into the Archive; the site's own ingest job picks
        // it up and the schedule page fills in — no separate process, no manual step.
        const string gamesKey = "rest/games/20260803T031324Z.json";
        await site.ArchiveFixtureAsync(gamesKey, GamesSnapshot);
        // Waited for through the ledger rather than through the page: the first game id to
        // appear says the ingest has started, which is not the same claim, and the count
        // below is a claim about a finished one (issues #108, #110). It holds on its own
        // terms — the ledger entry is written after the whole snapshot has committed — so
        // it stays right whatever the ingestor does between its saves.
        await site.WaitForIngestAsync(gamesKey);

        var schedule = await site.GetHomePageAsync();
        Assert.Contains($"data-game-id=\"{GameId}\"", schedule);
        // 32 entries in the snapshot, 30 fixtures: two of them are entries the provider
        // abandoned at first pitch and the site does not render (issue #16).
        Assert.Equal(30, HtmlAssert.GameRowCount(schedule));

        // A boxscore lands later, under its per-game prefix; a later poll ingests it and
        // the play-by-play reaches the box score page.
        await site.ArchiveFixtureAsync(
            $"rest/boxscore/{GameId}/20260803T025118Z.json", FinalBoxscore);
        await site.WaitForPageAsync(
            $"/games/{GameId}",
            html => html.Contains("data-play-sequence=\"102\"", StringComparison.Ordinal));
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
}
