using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class LeaderboardTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";

    // The two archived final games. Their rosters are disjoint, so every player's
    // season line comes from exactly one game and equals her official boxscore line.
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string LaNyBoxscore = "boxscore-8alsgvzc90ypwphl-20260803T164856Z.json";

    private const string CorruptedBoxscore = "boxscore-corrupted-gianelloni-hits.json";

    private const string GianelloniId = "v3d0akr1chosb9hc";

    /// <summary>
    /// Diana Ibarra, traded from New York to Los Angeles mid-season: the feed minted her a
    /// second player id with the move (docs/api-recon.md caveat 53), and her league record
    /// names the New York one.
    /// </summary>
    private const string IbarraNewYorkId = "moizfkn9dtrm4vno";

    private const string IbarraLosAngelesId = "27svefz41ds4k58k";

    /// <summary>The first page of the whole regular season, which holds both her games.</summary>
    private const string WholeSeasonFirstPage = "games-index-20260904T003617Z-000000.json";

    /// <summary>SF at LA, 2026-08-21: Ibarra leading off for Los Angeles.</summary>
    private const string SfLaBoxscore = "boxscore-awbrugq1q63c3uph-20260903T011806Z.json";

    private static async Task<SiteHarness> StartWithBothFinalsAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        await site.IngestBoxscoreAsync(LaNyBoxscore);
        return site;
    }

    [Fact]
    public async Task BattingLeaderboard_DefaultsToQualifiedPlayersByAverage()
    {
        await using var site = await StartWithBothFinalsAsync(postgres);

        var html = await site.GetPageAsync("/leaders/batting");
        var names = FirstCells(html);

        // Every team has completed one game, so qualification is PA ≥ 3.1: 22 of the
        // 55 players with a batting line qualify.
        Assert.Equal(22, names.Count);

        // Benites and Lahners are tied at 1.000; the tie breaks alphabetically.
        Assert.Equal("Denae Benites", names[0]);
        Assert.Equal("Kylee Lahners", names[1]);
        Assert.Equal("Alexia Jorge", names[2]);

        // Player, Team, G, PA, AB, R, H, 2B, 3B, HR, RBI, BB, SO, SB, CS, AVG, OBP, SLG, OPS.
        Assert.Equal(
            ["Denae Benites", "New York Heights", "1", "4", "4", "3", "4", "0", "0", "1", "2", "0", "0", "1", "0", "1.000", "1.000", "1.750", "2.750"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-leaderboard-player-id", PlayerId(html, 0))));
    }

    [Fact]
    public async Task BattingLeaderboard_SortsByAnyColumnInBothDirections()
    {
        await using var site = await StartWithBothFinalsAsync(postgres);

        // Hondras drove in 4, the only unique league lead in RBI.
        var byRbi = FirstCells(await site.GetPageAsync("/leaders/batting?sort=rbi&dir=desc"));
        Assert.Equal("Amira Hondras", byRbi[0]);

        // Ascending: the .000 hitters, tied, break alphabetically.
        var byAvgAscending = FirstCells(await site.GetPageAsync("/leaders/batting?sort=avg&dir=asc"));
        Assert.Equal("Ashton Lansdell", byAvgAscending[0]);

        // Header links are plain crawlable URLs carrying sort and direction.
        var html = await site.GetPageAsync("/leaders/batting");
        Assert.Contains("/leaders/batting?sort=ops&amp;dir=desc", html);
    }

    [Fact]
    public async Task BattingLeaderboard_TogglesBetweenQualifiedAndAllPlayers()
    {
        await using var site = await StartWithBothFinalsAsync(postgres);

        // Day-Bedard batted three times — under the 3.1 PA threshold.
        var qualified = FirstCells(await site.GetPageAsync("/leaders/batting"));
        Assert.DoesNotContain("Ela Day-Bedard", qualified);

        // 47 players batted, ran, or stole across the two games; players who only
        // fielded have no derived batting line and no leaderboard row.
        var all = FirstCells(await site.GetPageAsync("/leaders/batting?sort=avg&dir=desc&players=all"));
        Assert.Contains("Ela Day-Bedard", all);
        Assert.Equal(47, all.Count);
    }

    [Fact]
    public async Task PitchingLeaderboard_DefaultsToQualifiedPlayersByEra()
    {
        await using var site = await StartWithBothFinalsAsync(postgres);

        var html = await site.GetPageAsync("/leaders/pitching");
        var names = FirstCells(html);

        // 12 of 13 pitchers qualify (≥1 IP per team game); ERA ascending, ties
        // alphabetical.
        Assert.Equal(12, names.Count);
        Assert.Equal("Gigi Schiano", names[0]);
        Assert.DoesNotContain("Jaida Lee", names); // 0.1 IP in relief

        // Player, Team, G, IP, H, R, ER, BB, SO, ERA, WHIP, K/BB.
        Assert.Equal(
            ["Kelsie Whitmore", "San Francisco Firebells", "1", "3.0", "1", "1", "0", "2", "1", "0.00", "1.00", "0.50"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-leaderboard-player-id", "5htcb87cbshse09e")));

        var all = FirstCells(await site.GetPageAsync("/leaders/pitching?players=all"));
        Assert.Contains("Jaida Lee", all);

        // Padgham's 33.75 ERA leads the wrong end of the board.
        var byEraDescending = FirstCells(await site.GetPageAsync("/leaders/pitching?sort=era&dir=desc"));
        Assert.Equal("Raine Padgham", byEraDescending[0]);
    }

    /// <summary>
    /// A line the site could not prove is on the board carrying the league's figure for it
    /// (ADR-0011), where before it was on no board at all. A later snapshot that proves the
    /// derivation changes which record the row came from and not whether there is a row.
    /// </summary>
    [Fact]
    public async Task AFallbackLine_IsOnTheBoardWithTheLeaguesFigure()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(LaNyBoxscore);
        await site.IngestBoxscoreAsync(CorruptedBoxscore);

        // The tampered stat is Gianelloni's hits, 3 -> 4, so hers is the only line the
        // SF@BOS game falls back for — and 4 is the figure the board shows.
        var quarantined = await site.GetPageAsync("/leaders/batting?players=all");
        Assert.Contains("Denae Benites", FirstCells(quarantined));
        Assert.Contains("Amanda Gianelloni", FirstCells(quarantined));
        Assert.Equal("4", HtmlAssert.Cells(
            HtmlAssert.TableRow(quarantined, "data-leaderboard-player-id", GianelloniId))[6]);

        // The corrected snapshot reconciles, and the row becomes the derivation's own.
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        var corrected = await site.GetPageAsync("/leaders/batting?players=all");
        Assert.Equal("3", HtmlAssert.Cells(
            HtmlAssert.TableRow(corrected, "data-leaderboard-player-id", GianelloniId))[6]);
    }

    /// <summary>
    /// A woman the feed knows by two ids is one row on the board (#227): one line summing
    /// the games of both, under the club she plays for now, linked to her canonical page.
    /// Before, she was two rows, each half her season and neither one qualifying.
    /// </summary>
    [Fact]
    public async Task AWomanWithTwoIds_IsOneRowSummingBoth()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(WholeSeasonFirstPage);
        await site.IngestBoxscoreAsync(LaNyBoxscore);
        await site.IngestBoxscoreAsync(SfLaBoxscore);

        var html = await site.GetPageAsync("/leaders/batting?players=all");

        Assert.Single(FirstCells(html), name => name == "Diana Ibarra");
        Assert.DoesNotContain($"data-leaderboard-player-id=\"{IbarraLosAngelesId}\"", html);

        var row = HtmlAssert.TableRow(html, "data-leaderboard-player-id", IbarraNewYorkId);
        Assert.Contains($"href=\"/players/{IbarraNewYorkId}\"", row);

        // By hand from the two box scores. For New York on 08-02 she went 1 for 2; for Los
        // Angeles on 08-21 she walked in her only plate appearance. So 2 G, 3 PA, 2 AB, 1 H,
        // 1 BB: .500 / .667 (2 of 3) / .500 (1 total base in 2 AB) / 1.167.
        // Player, Team, G, PA, AB, R, H, 2B, 3B, HR, RBI, BB, SO, SB, CS, AVG, OBP, SLG, OPS.
        Assert.Equal(
            ["Diana Ibarra", "Los Angeles Queens", "2", "3", "2", "0", "1", "0", "0", "0", "0", "1", "0", "0", "0", ".500", ".667", ".500", "1.167"],
            HtmlAssert.Cells(row));
    }

    /// <summary>The first cell (player name) of each leaderboard row, in document order.</summary>
    private static List<string> FirstCells(string html) =>
        Regex.Matches(html, """<tr[^>]*data-leaderboard-player-id="[^"]*".*?</tr>""", RegexOptions.Singleline)
            .Select(m => HtmlAssert.Cells(m.Value)[0])
            .ToList();

    /// <summary>The provider player id of the row at the given index.</summary>
    private static string PlayerId(string html, int index) =>
        Regex.Matches(html, "data-leaderboard-player-id=\"([^\"]*)\"")[index].Groups[1].Value;
}
