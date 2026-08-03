using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class StandingsTests(PostgresFixture postgres)
{
    // Same archived snapshots as SchedulePageTests. The later one has two final games:
    // Queens 10-8 over Heights, Firebells 11-3 over Hunters.
    private const string EarlySnapshot = "games-index-20260803T004813Z.json";
    private const string LateSnapshot = "games-index-20260803T031324Z.json";

    private const string Queens = "v4gisr4rbgmn67b0";
    private const string Heights = "fttth861nft1j2s7";
    private const string Firebells = "vhubhz8li07tmgq8";
    private const string Hunters = "9f08or2mffx81409";

    [Fact]
    public async Task HomePage_ShowsStandingsComputedFromFinalGames()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(LateSnapshot);

        var html = await site.GetHomePageAsync();

        // 1-0 teams ahead of 0-1 teams; ties broken by run differential.
        Assert.Equal([Firebells, Queens, Heights, Hunters], StandingsOrder(html));

        AssertStandingsRow(html, Firebells, "San Francisco Firebells", "1", "0", "1.000", "—", "+8");
        AssertStandingsRow(html, Queens, "Los Angeles Queens", "1", "0", "1.000", "—", "+2");
        AssertStandingsRow(html, Heights, "New York Heights", "0", "1", ".000", "1.0", "-2");
        AssertStandingsRow(html, Hunters, "Boston Hunters", "0", "1", ".000", "1.0", "-8");
    }

    [Fact]
    public async Task Standings_ExcludeGamesThatAreNotFinal()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(EarlySnapshot);

        var html = await site.GetHomePageAsync();

        // Only one game is final. The in-progress game (Firebells 9, Hunters 1) must not
        // count: both teams sit 0-0, half a game behind the 1-0 Queens. Ties broken by name.
        Assert.Equal([Queens, Hunters, Firebells, Heights], StandingsOrder(html));

        AssertStandingsRow(html, Queens, "Los Angeles Queens", "1", "0", "1.000", "—", "+2");
        AssertStandingsRow(html, Hunters, "Boston Hunters", "0", "0", ".000", "0.5", "0");
        AssertStandingsRow(html, Firebells, "San Francisco Firebells", "0", "0", ".000", "0.5", "0");
        AssertStandingsRow(html, Heights, "New York Heights", "0", "1", ".000", "1.0", "-2");
    }

    /// <summary>Provider team ids in the order the standings table lists them.</summary>
    private static IReadOnlyList<string> StandingsOrder(string html) =>
        Regex.Matches(html, """data-standings-team-id="([^"]+)""").Select(m => m.Groups[1].Value).ToList();

    /// <summary>
    /// Asserts the standings row for the team reads: name, W, L, PCT, GB, run differential.
    /// </summary>
    private static void AssertStandingsRow(
        string html, string teamId, string name, string wins, string losses, string pct, string gamesBack, string runDiff)
    {
        var row = HtmlAssert.TableRow(html, "data-standings-team-id", teamId);
        Assert.Equal([name, wins, losses, pct, gamesBack, runDiff], HtmlAssert.Cells(row));
    }
}
