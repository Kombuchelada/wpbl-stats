using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class QuarantineTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string GameId = "qk2oug9ikob2a1hl";
    private const string FinalBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    // The final snapshot with one official stat tampered (Gianelloni's hits 3 → 4), so
    // its derived totals cannot reconcile.
    private const string CorruptedBoxscore = "boxscore-corrupted-gianelloni-hits.json";

    [Fact]
    public async Task MismatchedGame_IsQuarantinedAndListedWithItsDiscrepancy()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(CorruptedBoxscore);

        var html = await site.GetPageAsync("/quarantine");

        Assert.Contains($"data-quarantined-game-id=\"{GameId}\"", html);
        Assert.Contains("Amanda Gianelloni", html);
        Assert.Contains("derived 3, boxscore 4", html);

        // The empty state is what this page renders before _games is assigned, so a response
        // carrying both it and the game above would be a half-rendered page reaching the
        // browser — the failure mode RenderPolicyTests exists to keep unreachable (issue
        // #67). Not a probe of the intermediate render, which a warm connection pool may
        // skip entirely: a tripwire on the response, which streaming rendering trips every
        // time.
        Assert.DoesNotContain("data-quarantine-empty", html);
    }

    [Fact]
    public async Task CleanGame_IsNotQuarantined()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync("/quarantine");

        Assert.Contains("data-quarantine-empty", html);
        Assert.DoesNotContain("data-quarantined-game-id", html);
    }

    [Fact]
    public async Task CorrectedSnapshot_LiftsTheQuarantine()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(CorruptedBoxscore);

        // The provider later serves a corrected snapshot that reconciles.
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync("/quarantine");
        Assert.Contains("data-quarantine-empty", html);
    }
}
