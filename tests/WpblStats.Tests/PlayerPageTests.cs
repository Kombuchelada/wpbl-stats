using System.Net;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class PlayerPageTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string SfBosGameId = "qk2oug9ikob2a1hl";

    private const string GianelloniId = "v3d0akr1chosb9hc";
    private const string WhitmoreId = "5htcb87cbshse09e";

    private static async Task<SiteHarness> StartWithFinalAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        return site;
    }

    [Fact]
    public async Task PlayerPage_ShowsBioSeasonLineAndGameLog()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/players/{GianelloniId}");

        Assert.Contains("<h1>Amanda Gianelloni</h1>", html);
        Assert.Contains("#5 · Bats R · Throws R · San Francisco Firebells", WebUtility.HtmlDecode(html));

        // Season line: G PA AB R H 2B 3B HR RBI BB SO SB CS AVG OBP SLG OPS — the same
        // values the leaderboard shows.
        var seasonTable = HtmlAssert.Table(html, "data-season-batting");
        Assert.Equal(
            ["1", "5", "5", "1", "3", "0", "0", "0", "3", "0", "1", "1", "0", ".600", ".600", ".600", "1.200"],
            HtmlAssert.Cells(seasonTable));

        // One game-log row, linking to that game's box score.
        var logRow = HtmlAssert.TableRow(html, "data-log-game-id", SfBosGameId);
        Assert.Contains($"href=\"/games/{SfBosGameId}\"", logRow);
        Assert.Equal(
            ["2026-08-02 23:30 UTC", "at Boston Hunters", "5", "1", "3", "0", "0", "0", "3", "0", "1", "1"],
            HtmlAssert.Cells(logRow));
    }

    [Fact]
    public async Task TwoWayPlayer_ShowsBattingAndPitchingSections()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/players/{WhitmoreId}");

        // Whitmore batted second and started the game on the mound.
        Assert.Contains("data-season-batting", html);
        Assert.Equal(
            ["1", "3.0", "1", "1", "0", "2", "1", "0.00", "1.00"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-season-pitching")));
        Assert.Contains("data-pitching-log", html);
    }

    [Fact]
    public async Task LeaderboardAndBoxscore_LinkToPlayerPages()
    {
        await using var site = await StartWithFinalAsync(postgres);

        Assert.Contains($"href=\"/players/{GianelloniId}\"",
            await site.GetPageAsync("/leaders/batting"));
        Assert.Contains($"href=\"/players/{WhitmoreId}\"",
            await site.GetPageAsync("/leaders/pitching"));
        Assert.Contains($"href=\"/players/{GianelloniId}\"",
            await site.GetPageAsync($"/games/{SfBosGameId}"));
    }

    [Fact]
    public async Task UnknownPlayer_Is404()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var response = await site.GetAsync("/players/nobody");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
