using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The schema is season-scoped but multi-season UI is out of MVP scope (#19): once a
/// second season exists, player and team pages deliberately show the latest season
/// instead of throwing on ambiguous single-row queries.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class MultiSeasonTests(PostgresFixture postgres)
{
    private const string FirstSeasonSnapshot = "games-index-20260803T031324Z.json";
    private const string FirstSeasonBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string FirstSeasonGameId = "qk2oug9ikob2a1hl";

    // The same SF@BOS final transplanted into a synthetic 2027 season: same team and
    // player provider ids, new season and game ids.
    private const string SecondSeasonSnapshot = "games-index-second-season.json";
    private const string SecondSeasonBoxscore = "boxscore-second-season.json";
    private const string SecondSeasonGameId = "x2027gamex000001";

    private const string GianelloniId = "v3d0akr1chosb9hc";
    private const string FirebellsId = "vhubhz8li07tmgq8";

    private static async Task<SiteHarness> StartWithTwoSeasonsAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(FirstSeasonSnapshot);
        await site.IngestBoxscoreAsync(FirstSeasonBoxscore);
        await site.IngestGamesIndexAsync(SecondSeasonSnapshot);
        await site.IngestBoxscoreAsync(SecondSeasonBoxscore);
        return site;
    }

    [Fact]
    public async Task PlayerPage_ShowsTheLatestSeasonOnly()
    {
        await using var site = await StartWithTwoSeasonsAsync(postgres);

        var html = await site.GetPageAsync($"/players/{GianelloniId}");

        // One season line (the 2027 one), and a game log confined to that season.
        Assert.Contains("<h1>Amanda Gianelloni</h1>", html);
        HtmlAssert.TableRow(html, "data-log-game-id", SecondSeasonGameId);
        Assert.DoesNotContain($"data-log-game-id=\"{FirstSeasonGameId}\"", html);
    }

    [Fact]
    public async Task TeamPage_ShowsTheLatestSeasonOnly()
    {
        await using var site = await StartWithTwoSeasonsAsync(postgres);

        var html = await site.GetPageAsync($"/teams/{FirebellsId}");

        Assert.Contains("San Francisco Firebells", html);
        // Schedule and roster come from the 2027 team row.
        HtmlAssert.TableRow(html, "data-schedule-game-id", SecondSeasonGameId);
        Assert.DoesNotContain($"data-schedule-game-id=\"{FirstSeasonGameId}\"", html);
        HtmlAssert.TableRow(html, "data-roster-player-id", GianelloniId);
    }
}
