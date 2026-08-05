using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// Every number on a game's page traces back to the snapshots it was derived from: the
/// game carries the Archive key of the games-index snapshot that scheduled it and of the
/// boxscore snapshot its lines came from, and the page shows both (issue #17).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ProvenanceTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string GameId = "qk2oug9ikob2a1hl";
    private const string EarlyBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T004813Z.json";
    private const string FinalBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    private const string GamesKey = "rest/games/20260803T031324Z.json";
    private const string BoxscoreKey = $"rest/boxscore/{GameId}/20260803T025118Z.json";

    [Fact]
    public async Task IngestedGame_CarriesTheArchiveKeysItWasDerivedFrom()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        // The whole production path: the job reads these keys out of the Archive, so the
        // provenance the page shows is the key the bytes actually came from.
        await site.ArchiveFixtureAsync(GamesKey, GamesSnapshot);
        await site.ArchiveFixtureAsync(BoxscoreKey, FinalBoxscore);

        // The game page only exists once the games index has been ingested; waiting for
        // the schedule first keeps this test failing on provenance, not on a 404.
        await site.WaitForPageAsync(
            "/", page => page.Contains($"data-game-id=\"{GameId}\"", StringComparison.Ordinal));

        var html = await site.WaitForPageAsync(
            $"/games/{GameId}", page => page.Contains($"data-boxscore-snapshot=\"{BoxscoreKey}\"", StringComparison.Ordinal));

        Assert.Contains($"data-games-index-snapshot=\"{GamesKey}\"", html);
    }

    [Fact]
    public async Task SupersededSnapshot_DoesNotClaimProvenance()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot, GamesKey);
        await site.IngestBoxscoreAsync(FinalBoxscore, BoxscoreKey);

        // An out-of-order snapshot older than what the game already carries changes
        // nothing — including which snapshot the page credits for the numbers on it.
        await site.IngestBoxscoreAsync(EarlyBoxscore, $"rest/boxscore/{GameId}/20260803T004813Z.json");

        var html = await site.GetPageAsync($"/games/{GameId}");

        Assert.Contains($"data-boxscore-snapshot=\"{BoxscoreKey}\"", html);
    }

    [Fact]
    public async Task GameWithNoBoxscoreYet_ShowsOnlyTheSnapshotItHas()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot, GamesKey);

        var html = await site.GetPageAsync($"/games/{GameId}");

        Assert.Contains($"data-games-index-snapshot=\"{GamesKey}\"", html);
        Assert.DoesNotContain("data-boxscore-snapshot", html);
    }
}
