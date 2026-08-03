using System.Net;
using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class BoxscorePageTests(PostgresFixture postgres)
{
    // Real archived snapshot of GET /v1/games taken after game qk2oug9ikob2a1hl went final.
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";

    // Real archived snapshots of GET /v1/games/qk2oug9ikob2a1hl/boxscore: mid-game
    // (top of the 3rd) and after the game went final (11-3 away win).
    private const string GameId = "qk2oug9ikob2a1hl";
    private const string EarlyBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T004813Z.json";
    private const string FinalBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    private const string AwayTeamId = "vhubhz8li07tmgq8"; // San Francisco Firebells
    private const string HomeTeamId = "9f08or2mffx81409"; // Boston Hunters

    [Fact]
    public async Task BoxscorePage_ShowsTheLinescore()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync($"/games/{GameId}");

        // Team, runs per inning, then R/H/E totals.
        Assert.Equal(
            ["San Francisco Firebells", "1", "2", "7", "0", "0", "1", "0", "11", "15", "3"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-linescore-team-id", AwayTeamId)));
        Assert.Equal(
            ["Boston Hunters", "0", "1", "0", "2", "0", "0", "0", "3", "2", "0"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-linescore-team-id", HomeTeamId)));
    }

    [Fact]
    public async Task BoxscorePage_ShowsBothTeamsBattingTables()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync($"/games/{GameId}");

        // Player, position, AB, R, H, RBI, BB, SO. Presto omitted Gianelloni's zero 'bb'
        // key and Blunt's zero 'so' key; both render as 0.
        Assert.Equal(
            ["Amanda Gianelloni", "2b", "5", "1", "3", "3", "0", "1"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-batting-player-id", "v3d0akr1chosb9hc")));
        Assert.Equal(
            ["Kate Blunt", "2b", "3", "0", "0", "0", "1", "0"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-batting-player-id", "6yezcikkcsqlcbk4")));

        // Each team's table lists its batters in lineup order, leadoff hitter first.
        var awayBatters = PlayerIds(Table(html, "batting", AwayTeamId), "batting");
        var homeBatters = PlayerIds(Table(html, "batting", HomeTeamId), "batting");
        Assert.Equal(12, awayBatters.Count);
        Assert.Equal(14, homeBatters.Count);
        Assert.Equal("v3d0akr1chosb9hc", awayBatters[0]); // Gianelloni, batting 1st
        Assert.Equal("6yezcikkcsqlcbk4", homeBatters[0]); // Blunt, batting 1st
    }

    [Fact]
    public async Task BoxscorePage_ShowsBothTeamsPitchingTables()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync($"/games/{GameId}");

        // Player, IP, H, R, ER, BB, SO.
        Assert.Equal(
            ["Kelsie Whitmore", "3.0", "1", "1", "0", "2", "1"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-pitching-player-id", "5htcb87cbshse09e")));
        Assert.Equal(
            ["Raine Padgham", "2.2", "9", "10", "10", "3", "3"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-pitching-player-id", "0bmjr7fj9cu71yvt")));

        // Albayati pitched two perfect innings, so Presto omitted her zero 'h', 'r',
        // 'er', and 'bb' keys entirely; all render as 0.
        Assert.Equal(
            ["Jill Albayati", "2.0", "0", "0", "0", "0", "1"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-pitching-player-id", "bpyqct4a85lh306g")));

        // Pitchers appear in the order they entered the game.
        Assert.Equal(
            ["5htcb87cbshse09e", "wqe4emzjph7jjxbe", "bpyqct4a85lh306g"], // Whitmore, Eckert, Albayati
            PlayerIds(Table(html, "pitching", AwayTeamId), "pitching"));
    }

    [Fact]
    public async Task IngestingSameBoxscoreTwice_YieldsIdenticalPage()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        await site.IngestBoxscoreAsync(FinalBoxscore);
        var first = await site.GetPageAsync($"/games/{GameId}");

        await site.IngestBoxscoreAsync(FinalBoxscore);
        var second = await site.GetPageAsync($"/games/{GameId}");

        Assert.Equal(first, second);
    }

    [Fact]
    public async Task NewerBoxscore_UpdatesLinesInPlace()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        // Mid-game snapshot: three innings played, 9-1.
        await site.IngestBoxscoreAsync(EarlyBoxscore);
        var midGame = await site.GetPageAsync($"/games/{GameId}");
        Assert.Equal(
            ["San Francisco Firebells", "1", "2", "6", "9", "9", "1"],
            HtmlAssert.Cells(HtmlAssert.TableRow(midGame, "data-linescore-team-id", AwayTeamId)));

        await site.IngestBoxscoreAsync(FinalBoxscore);
        var final = await site.GetPageAsync($"/games/{GameId}");

        // The newer snapshot replaced the linescore and lines rather than adding rows.
        Assert.Equal(
            ["San Francisco Firebells", "1", "2", "7", "0", "0", "1", "0", "11", "15", "3"],
            HtmlAssert.Cells(HtmlAssert.TableRow(final, "data-linescore-team-id", AwayTeamId)));
        Assert.Single(Regex.Matches(final, "data-batting-player-id=\"v3d0akr1chosb9hc\""));
        Assert.Equal(
            ["Amanda Gianelloni", "2b", "5", "1", "3", "3", "0", "1"],
            HtmlAssert.Cells(HtmlAssert.TableRow(final, "data-batting-player-id", "v3d0akr1chosb9hc")));
    }

    [Fact]
    public async Task OlderBoxscore_DoesNotRegressNewerState()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        // Ingest out of capture order: files can arrive late or be replayed after a restart.
        await site.IngestBoxscoreAsync(FinalBoxscore);
        var beforeReplay = await site.GetPageAsync($"/games/{GameId}");

        await site.IngestBoxscoreAsync(EarlyBoxscore);
        var afterReplay = await site.GetPageAsync($"/games/{GameId}");

        Assert.Equal(beforeReplay, afterReplay);
    }

    [Fact]
    public async Task EmptyShellBoxscore_IngestsAsNothing()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        // The provider serves 786-byte empty shells for unplayed games: Not Started,
        // blank team ids, null line/players. Ingesting one must succeed and change nothing.
        await site.IngestBoxscoreAsync("boxscore-zt2mnfuxzjr3dbaw-20260803T005315Z.json");

        var html = await site.GetPageAsync("/games/zt2mnfuxzjr3dbaw");
        Assert.Contains("No box score", html);
    }

    [Fact]
    public async Task BoxscorePage_ForGameWithoutBoxscoreData_ShowsTheScheduledGame()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        // Not started at capture time, so no boxscore payload exists for it.
        var html = await site.GetPageAsync("/games/v7zr9elz0xc5lqbw");

        Assert.Contains("Boston Hunters", html);
        Assert.Contains("Los Angeles Queens", html);
        Assert.Contains("Not Started", html);
        Assert.Contains("No box score", html);
    }

    [Fact]
    public async Task BoxscorePage_ForUnknownGame_Returns404()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        var response = await site.GetAsync("/games/nosuchgameid0000");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>The markup of the given team's batting or pitching table.</summary>
    private static string Table(string html, string kind, string teamId) =>
        HtmlAssert.Table(html, $"data-{kind}-team-id", teamId);

    /// <summary>Player provider ids in document order within a batting or pitching table.</summary>
    private static List<string> PlayerIds(string table, string kind) =>
        Regex.Matches(table, $"data-{kind}-player-id=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
}
