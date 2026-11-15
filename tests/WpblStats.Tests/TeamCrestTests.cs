using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;
using WpblStats.Tests.Harness;
using WpblStats.Web;

namespace WpblStats.Tests;

/// <summary>
/// The club marks: hotlinked from the league's CDN like the player portraits, and never
/// held here (issue #33, #74). Two things are load-bearing — the URL only exists inside a
/// rendered <c>&lt;img&gt;</c> in their payload (api-recon caveat 35), and a logo can be
/// absent or withdrawn, so the empty state is designed rather than a broken image.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class TeamCrestTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string StandingsSnapshot = "standings-c9sgab9f9yx00z75-20260809T021434Z.json";
    private const string Venues = "wp-venues-20260807T212528Z.json";
    private const string Teams = "wp-teams-20260807T212528Z.json";
    private const string Games = "wp-games-20260807T212528Z.json";

    private const string SfBosGameId = "qk2oug9ikob2a1hl";
    private const string Firebells = "vhubhz8li07tmgq8";
    private const string Heights = "fttth861nft1j2s7";

    private static async Task<SiteHarness> StartWithCrestsAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        await site.IngestStandingsAsync(StandingsSnapshot);
        await site.IngestLeagueRecordsAsync(Venues, Teams, Games);
        return site;
    }

    [Fact]
    public void TheCrestUrl_AsksTheCdnForTheSizeTheSiteShows()
    {
        // The payload links the 300px rendition; every slot on this site is 48px at most.
        // i0.wp.com is a resizing proxy, so the published query is kept and only its size
        // changed — `fit` scales the mark inside the box where `resize` would crop it.
        var team = new Team
        {
            ProviderId = "x",
            CanonicalProviderId = "x",
            LogoUrl = "https://i0.wp.com/www.womensprobaseballleague.com/wp-content/uploads/"
                + "2026/07/ny-white-logo.png?fit=300%2C300&quality=80&ssl=1",
        };

        Assert.Equal(
            "https://i0.wp.com/www.womensprobaseballleague.com/wp-content/uploads/"
            + "2026/07/ny-white-logo.png?fit=96%2C96&quality=80&ssl=1",
            Display.TeamCrestUrl(team));
    }

    [Fact]
    public void ALogoFromSomewhereElse_IsServedAsPublished()
    {
        // The resize params mean nothing off the league's photon host, and inventing a
        // query for a URL we do not understand is how a working logo becomes a 404.
        var team = new Team { ProviderId = "x", CanonicalProviderId = "x", LogoUrl = "https://example.test/logo.png" };

        Assert.Equal("https://example.test/logo.png", Display.TeamCrestUrl(team));
    }

    [Fact]
    public async Task TheStandingsTable_HotlinksEachClubsMark()
    {
        await using var site = await StartWithCrestsAsync(postgres);

        var html = await site.GetHomePageAsync();

        var row = HtmlAssert.TableRow(html, "data-standings-team-id", Heights);
        Assert.Contains("data-team-crest", row);
        Assert.Contains("ny-white-logo.png?fit=96%2C96&amp;quality=80&amp;ssl=1", row);
        // Hotlinking says where their artwork lives; it may not be downgraded to
        // plaintext on the way, and it may not come from anywhere but the league.
        Assert.Contains("src=\"https://i0.wp.com/www.womensprobaseballleague.com/", row);
        // The mark is decorative: the team's name is right beside it in every placement,
        // so the row still reads as one team rather than two.
        Assert.Equal(["New York Heights", "1", "2", ".333", "1.5", "0"], HtmlAssert.Cells(row));
    }

    [Fact]
    public async Task ATeamsOwnPageAndItsBoxScoreSections_CarryTheMark()
    {
        await using var site = await StartWithCrestsAsync(postgres);

        var team = await site.GetPageAsync($"/teams/{Firebells}");
        Assert.Contains($"data-team-crest=\"{Firebells}\"", team);
        // The mark is inside the heading and hidden from the accessibility tree, so the
        // outline a screen reader or a crawler reads is still the club's name alone.
        Assert.Contains("San Francisco Firebells</h1>", team);

        // Their artwork, hotlinked from their CDN: the club's own page is credited for it
        // the way a player's portrait credits hers.
        Assert.Contains("data-team-credit", team);
        Assert.Contains("https://www.womensprobaseballleague.com/teams/", team);

        // Both clubs' sections on the box score, which is where a team name heads a table.
        var boxscore = await site.GetPageAsync($"/games/{SfBosGameId}");
        Assert.Contains($"data-team-crest=\"{Firebells}\"", boxscore);
        Assert.Contains("data-team-crest=\"9f08or2mffx81409\"", boxscore);
    }

    [Fact]
    public async Task APostseasonBoxScore_CarriesBothClubsMarks_ThoughTheLeagueNamesNeitherId()
    {
        // The postseason plays under team ids of its own (api-recon caveat 55), and the
        // league's records name only the regular season's. The alias table is what says
        // whose they are, so the club's record decorates them too.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync("games-index-5x0sxr7m1ntzd1z4-20260919T235354Z.json");
        await site.IngestBoxscoreAsync("boxscore-5x0sxr7m1ntzd1z4-20260914T200058Z.json");
        await site.IngestLeagueRecordsAsync(Venues, Teams, Games);

        var html = await site.GetPageAsync("/games/5x0sxr7m1ntzd1z4");

        // Each under the id the box score knows it by, and each with its own club's mark.
        Assert.Contains("data-team-crest=\"r622khgeymi55fwo\"", html);
        Assert.Contains("data-team-crest=\"rknw1oz8pl20apx4\"", html);
        Assert.Contains("/SF-I-R-1.webp?", html);
        Assert.Contains("/BOS-I-R.webp?", html);
    }

    [Fact]
    public async Task AClubWithNoLogo_GetsItsAbbreviationRatherThanABrokenImage()
    {
        await using var site = await StartWithCrestsAsync(postgres);

        // A logo can be withdrawn between one capture and the next, and half the reason
        // this is stored at all is that it may not be there.
        await site.ExecuteAsync(async db =>
        {
            foreach (var team in await db.Teams.Where(t => t.ProviderId == Firebells).ToListAsync())
                team.LogoUrl = "";
        });

        var html = await site.GetPageAsync($"/teams/{Firebells}");

        Assert.DoesNotContain($"data-team-crest=\"{Firebells}\"", html);
        Assert.Contains("data-team-crest-empty", html);
        Assert.Contains(">SF</span>", html);
    }

    [Fact]
    public async Task BeforeTheLeaguesTeamRecordsAreCaptured_NothingIsDrawnAtAll()
    {
        // No logo and no abbreviation: the chip would be an empty plate, which says less
        // than the blank space it replaced.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestStandingsAsync(StandingsSnapshot);

        var html = await site.GetHomePageAsync();

        Assert.Contains("data-standings-team-id", html);
        Assert.DoesNotContain("data-team-crest", html);
    }
}
