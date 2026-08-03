using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// Every stat table renders inside the StatTable scroll region, and every scroll
/// region is keyboard-reachable: role="region", a non-empty accessible label, and
/// tabindex="0". Without these the scrolled-off columns cannot be reached at all.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class StatTableTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    /// <summary>Pages that render at least this many stat tables.</summary>
    private static readonly (string Path, int Tables)[] PagesWithTables =
    [
        ("/", 2),                            // standings, schedule
        ("/leaders/batting", 1),
        ("/leaders/pitching", 1),
        ("/games/qk2oug9ikob2a1hl", 5),      // linescore + batting/pitching per team
        ("/players/v3d0akr1chosb9hc", 2),    // season batting + game log
        ("/teams/vhubhz8li07tmgq8", 4),      // batting, pitching, roster, schedule
        ("/styleguide", 1),                  // the sample stat table
    ];

    [Fact]
    public async Task EveryTable_RendersInsideALabelledKeyboardReachableScrollRegion()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);

        foreach (var (path, expectedTables) in PagesWithTables)
        {
            var html = await site.GetPageAsync(path);

            var tables = Regex.Matches(html, "<table").Count;
            Assert.True(tables >= expectedTables, $"{path}: expected at least {expectedTables} tables, found {tables}");

            var regions = Regex.Matches(html, """<div[^>]*role="region"[^>]*>""").Select(m => m.Value).ToList();
            Assert.Equal(tables, regions.Count);

            foreach (var region in regions)
            {
                var label = Regex.Match(region, "aria-label=\"([^\"]*)\"");
                Assert.True(label.Success && label.Groups[1].Value.Trim().Length > 0,
                    $"{path}: scroll region without a non-empty accessible label: {region}");
                Assert.Contains("tabindex=\"0\"", region);
            }
        }
    }
}
