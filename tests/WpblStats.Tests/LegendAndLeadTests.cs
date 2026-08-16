using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// Stat tables carry a legend spelling out their abbreviations, and player-page season
/// lines bold league-leading values, Baseball-Reference style (#20).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class LegendAndLeadTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string LaNyBoxscore = "boxscore-8alsgvzc90ypwphl-20260803T164856Z.json";
    private const string SfBosGameId = "qk2oug9ikob2a1hl";

    private const string BenitesId = "6fn9036v8jpxmptb";
    private const string WhitmoreId = "5htcb87cbshse09e";
    private const string FirebellsId = "vhubhz8li07tmgq8";

    private static async Task<SiteHarness> StartWithBothFinalsAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        await site.IngestBoxscoreAsync(LaNyBoxscore);
        return site;
    }

    [Fact]
    public async Task StatTables_CarryALegendDefiningTheirAbbreviations()
    {
        await using var site = await StartWithBothFinalsAsync(postgres);

        foreach (var (path, definition) in new[]
        {
            ("/leaders/batting", "Plate appearances"),
            ("/leaders/pitching", "Walks plus hits per inning pitched"),
            ($"/players/{BenitesId}", "On-base plus slugging"),
            ($"/teams/{FirebellsId}", "Earned run average"),
            ($"/games/{SfBosGameId}", "Runs batted in"),
        })
        {
            var html = await site.GetPageAsync(path);
            Assert.Contains("data-stat-legend", html);
            Assert.Contains(definition, html);
        }
    }

    /// <summary>
    /// The player-page legend is built from the tables the page actually shows (#127), so
    /// this holds the other direction of that bargain: every abbreviation those tables
    /// put in a column header is defined below them. Checked on a fielder's page and a
    /// pitcher's, whose tables differ. Date and Opponent are the game logs' two
    /// plain-word columns — not abbreviations, so not the legend's to define.
    /// </summary>
    [Fact]
    public async Task PlayerPageLegend_DefinesEveryColumnItsTablesShow()
    {
        await using var site = await StartWithBothFinalsAsync(postgres);

        foreach (var playerId in new[] { BenitesId, WhitmoreId })
        {
            var html = await site.GetPageAsync($"/players/{playerId}");
            var defined = Regex.Matches(html, """<dt>(?:<strong>)?([^<]+)""")
                .Select(m => m.Groups[1].Value)
                .ToHashSet();
            var headers = Regex.Matches(html, """<th scope="col"[^>]*>([^<]+)</th>""")
                .Select(m => m.Groups[1].Value)
                .Where(h => h is not ("Date" or "Opponent"))
                .Distinct();

            Assert.All(headers, h =>
                Assert.True(defined.Contains(h), $"/players/{playerId}: '{h}' has no legend entry"));
        }
    }

    [Fact]
    public async Task PlayerSeasonBatting_BoldsLeagueLeads_ButNeverZeroOnes()
    {
        await using var site = await StartWithBothFinalsAsync(postgres);

        // Benites ties the qualified AVG lead at 1.000; her 4 PA trail Gianelloni's 5;
        // nobody in the league has a triple, and an all-zero column has no leader.
        var html = await site.GetPageAsync($"/players/{BenitesId}");
        var cells = HtmlAssert.RawCells(HtmlAssert.Table(html, "data-season-batting"));

        // G PA AB R H 2B 3B HR RBI BB SO SB CS AVG OBP SLG OPS
        Assert.Contains("data-league-lead", cells[13]);
        Assert.DoesNotContain("data-league-lead", cells[1]);
        Assert.DoesNotContain("data-league-lead", cells[6]);
    }

    [Fact]
    public async Task PlayerSeasonPitching_BoldsTheEraLead_AtTheLowEnd()
    {
        await using var site = await StartWithBothFinalsAsync(postgres);

        // Whitmore ties the qualified ERA lead at 0.00 — the *lowest* value leads.
        var html = await site.GetPageAsync($"/players/{WhitmoreId}");
        var cells = HtmlAssert.RawCells(HtmlAssert.Table(html, "data-season-pitching"));

        // G IP H R ER BB SO ERA WHIP
        Assert.Contains("data-league-lead", cells[7]);
    }
}
