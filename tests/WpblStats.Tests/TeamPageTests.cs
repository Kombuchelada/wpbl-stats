using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class TeamPageTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string SfBosGameId = "qk2oug9ikob2a1hl";

    private const string SfTeamId = "vhubhz8li07tmgq8";

    // A later games index, and the club that played both of the games the provider ever
    // labelled "Final - 8 innings" — one real, one a rolled clock (api-recon caveat 39).
    private const string EightInningsSnapshot = "games-index-20260814T161403Z.json";
    private const string BostonTeamId = "9f08or2mffx81409";
    private const string GianelloniId = "v3d0akr1chosb9hc";

    private static async Task<SiteHarness> StartWithFinalAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        return site;
    }

    [Fact]
    public async Task TeamPage_ShowsRosterLinkingToPlayerPages()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/teams/{SfTeamId}");

        // The club's mark leads the heading (#74), so the name no longer opens the tag.
        Assert.Contains("San Francisco Firebells</h1>", html);

        // 12 Firebells have appeared in a boxscore so far.
        var roster = HtmlAssert.Table(html, "data-team-roster");
        Assert.Equal(12, roster.Split("data-roster-player-id").Length - 1);
        var gianelloni = HtmlAssert.TableRow(html, "data-roster-player-id", GianelloniId);
        Assert.Contains($"href=\"/players/{GianelloniId}\"", gianelloni);
        Assert.Equal(["5", "Amanda Gianelloni", "R", "R"], HtmlAssert.Cells(gianelloni));
    }

    [Fact]
    public async Task TeamPage_ShowsScheduleWithResultsLinkingToBoxScores()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/teams/{SfTeamId}");

        // All 16 of the team's scheduled games appear; the played one carries a result.
        var played = HtmlAssert.TableRow(html, "data-schedule-game-id", SfBosGameId);
        Assert.Contains($"href=\"/games/{SfBosGameId}\"", played);
        Assert.Equal(
            ["2026-08-02 11:30 PM UTC", "at Boston Hunters", "W 11–3", "Final"],
            HtmlAssert.Cells(played));
    }

    [Fact]
    public async Task TeamSchedule_SaysFinalAndNothingElse()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(EightInningsSnapshot);

        var html = await site.GetPageAsync($"/teams/{BostonTeamId}");

        // Boston played both: the game that really went to extras and the one whose clock
        // was rolled past the last out. The column reads "Final" for each, the same as the
        // home page's does (SchedulePageTests) — a schedule cannot tell them apart and does
        // not try, and the result beside it still says who won.
        foreach (var gameId in new[] { "uqnlzivjhyjg4cj9", "oxmfgfm084vlisfi" })
        {
            var row = HtmlAssert.TableRow(html, "data-schedule-game-id", gameId);
            Assert.Contains("Final", row);
            Assert.DoesNotContain("innings", row);
        }
    }

    [Fact]
    public async Task TeamPage_ShowsTeamStatsSummedFromDerivedLines()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/teams/{SfTeamId}");

        // The sums of the Firebells' derived batting lines from their one final game:
        // PA AB R H 2B 3B HR RBI BB SO SB then AVG OBP SLG OPS.
        Assert.Equal(
            ["Total", "43", "33", "11", "15", "4", "0", "0", "11", "6", "4", "3", ".455", ".558", ".576", "1.134"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-team-batting-total")));

        // IP H R ER BB SO ERA WHIP — a shutout of earned runs (all three unearned).
        Assert.Equal(
            ["Total", "7.0", "2", "3", "0", "4", "6", "0.00", "0.86"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-team-pitching-total")));
    }

    [Fact]
    public async Task TeamStats_ShowARowPerPlayerThatAddsUpToTheTotal()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/teams/{SfTeamId}");

        // Her line from the one final game, and the link that makes the table a way into
        // the player pages rather than a wall of names: PA AB R H 2B 3B HR RBI BB SO SB
        // then AVG OBP SLG OPS.
        var gianelloni = HtmlAssert.TableRow(html, "data-team-batting-player-id", GianelloniId);
        Assert.Contains($"href=\"/players/{GianelloniId}\"", gianelloni);
        Assert.Equal(
            ["Amanda Gianelloni", "5", "5", "1", "3", "0", "0", "0", "3", "0", "1", "1", ".600", ".600", ".600", "1.200"],
            HtmlAssert.Cells(gianelloni));

        // What the rows are for: each counting column of the batting table sums to the
        // figure printed under it. This is the property the page would lose by reading
        // season lines instead of the club's own published game lines — a traded player's
        // season would land whole on one club and the column would stop adding up.
        AssertColumnsSumToTotal(html, "data-team-batting", "data-team-batting-total", through: 11);

        // Pitching, same property: IP is prose ("7.0") and ERA/WHIP are rates, so the six
        // counting columns between them are what adds.
        AssertColumnsSumToTotal(html, "data-team-pitching", "data-team-pitching-total", through: 6, from: 2);
    }

    /// <summary>
    /// Asserts the player rows of a team stat table sum to its Total row, over the
    /// counting columns only — <paramref name="from"/> to <paramref name="through"/>
    /// inclusive, indexed from the row header at 0.
    /// </summary>
    private static void AssertColumnsSumToTotal(
        string html, string table, string totalRow, int through, int from = 1)
    {
        var rows = HtmlAssert.Table(html, table);
        var total = HtmlAssert.Cells(HtmlAssert.TableRow(html, totalRow));
        var players = Regex
            .Matches(rows, """<tr[^>]*-player-id=".*?</tr>""", RegexOptions.Singleline)
            .Select(match => HtmlAssert.Cells(match.Value))
            .ToList();
        Assert.NotEmpty(players);

        for (var column = from; column <= through; column++)
        {
            var summed = players.Sum(cells => int.Parse(cells[column]));
            Assert.Equal(total[column], summed.ToString());
        }
    }

    [Fact]
    public async Task StandingsAndGameListings_LinkToTeamPages()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var home = await site.GetHomePageAsync();
        Assert.Contains($"href=\"/teams/{SfTeamId}\"", home);
    }
}
