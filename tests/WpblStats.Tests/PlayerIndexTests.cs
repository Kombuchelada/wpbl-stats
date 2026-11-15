using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The player directory at <c>/players</c> (issue #188) — the one page that makes every
/// player page reachable without the sitemap.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PlayerIndexTests(PostgresFixture postgres)
{
    private const string GianelloniId = SampleSite.GianelloniId;
    private const string SfTeamId = SampleSite.SfTeamId;

    /// <summary>
    /// Samantha Gutierrez, a substitute in the SF@BOS final whose only official line is
    /// explicit zeros: not on either leaderboard's qualified view, and still a player with
    /// a page.
    /// </summary>
    private const string GutierrezId = "0unpm1ekzapebqws";

    /// <summary>Diana Ibarra's two ids: New York's, which her league record names, and Los Angeles'.</summary>
    private const string IbarraNewYorkId = "moizfkn9dtrm4vno";

    private const string IbarraLosAngelesId = "27svefz41ds4k58k";

    [Fact]
    public async Task PlayerIndex_ListsEveryPlayerLinkingToHerPage()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var html = await site.GetPageAsync("/players");

        // The same 55 players the sitemap carries — that equality is the point of the page,
        // so it is asserted as a count rather than as a spot check.
        Assert.Equal(55, Regex.Matches(html, "data-index-player-id=").Count);

        var gianelloni = HtmlAssert.TableRow(html, "data-index-player-id", GianelloniId);
        Assert.Contains($"href=\"/players/{GianelloniId}\"", gianelloni);
        Assert.Contains($"href=\"/teams/{SfTeamId}\"", gianelloni);
        Assert.Equal(
            ["5", "Amanda Gianelloni", "San Francisco Firebells", "2B", "R", "R"],
            HtmlAssert.Cells(gianelloni));
    }

    /// <summary>
    /// A woman the feed knows by two ids is one entry (#227), linked to her page and never
    /// to the alias that redirects there. Diana Ibarra, traded from New York to Los Angeles:
    /// her page is the New York id, and the row says what she is now — the club she plays
    /// for and the number she wore in her latest box score, 6 for Los Angeles where it was
    /// 8 for New York.
    /// </summary>
    [Fact]
    public async Task AWomanWithTwoIds_IsListedOnceAtHerCanonicalPage()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync("games-index-20260904T003617Z-000000.json");
        await site.IngestBoxscoreAsync(SampleSite.LaNyBoxscore);
        await site.IngestBoxscoreAsync("boxscore-awbrugq1q63c3uph-20260903T011806Z.json");

        var html = await site.GetPageAsync("/players");

        Assert.DoesNotContain(IbarraLosAngelesId, html);
        var ibarra = HtmlAssert.TableRow(html, "data-index-player-id", IbarraNewYorkId);
        Assert.Contains($"href=\"/players/{IbarraNewYorkId}\"", ibarra);
        Assert.Equal(["6", "Diana Ibarra", "Los Angeles Queens", "", "R", "R"], HtmlAssert.Cells(ibarra));
    }

    /// <summary>
    /// The reason the page enumerates player rows rather than season lines: a player the
    /// qualified leaderboards will never show still has a page, and this is what links it.
    /// </summary>
    [Fact]
    public async Task PlayerIndex_IncludesAPlayerNoLeaderboardWouldShow()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var index = await site.GetPageAsync("/players");
        var batting = await site.GetPageAsync("/leaders/batting");

        Assert.Contains($"data-index-player-id=\"{GutierrezId}\"", index);
        Assert.DoesNotContain($"data-leaderboard-player-id=\"{GutierrezId}\"", batting);
    }

    /// <summary>
    /// A hub nothing links to is not a hub: the nav is what puts every player page one hop
    /// from a linked page instead of leaving them sitemap-only.
    /// </summary>
    [Fact]
    public async Task EveryPage_LinksToThePlayerIndex()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        foreach (var path in SampleSite.PageTypes)
            Assert.Contains("href=\"/players\"", await site.GetPageAsync(path));
    }

    /// <summary>
    /// Nothing here came out of a stat line, so the page makes no claim about where a
    /// figure came from — same as a team page's roster table (ADR-0011).
    /// </summary>
    [Fact]
    public async Task PlayerIndex_CarriesNoLeagueFiguresNotice()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var html = await site.GetPageAsync("/players");

        Assert.DoesNotContain("data-league-figures", html);
    }
}
