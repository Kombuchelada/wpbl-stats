using System.Net;
using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;
using WpblStats.Tests.Harness;
using WpblStats.Web.Freshness;

namespace WpblStats.Tests;

/// <summary>
/// What the site actually puts on a response, and what the rule makes of real ingested
/// games — the half of ADR-0007 that the unit tests in <see cref="PageFreshnessTests"/>
/// cannot see.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PageFreshnessHeaderTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    /// <summary>The SF/BOS game the box score above settles, and the teams and a player in it.</summary>
    private const string SettledGameId = "qk2oug9ikob2a1hl";

    private const string SfTeamId = "vhubhz8li07tmgq8";
    private const string GianelloniId = "v3d0akr1chosb9hc";

    /// <summary>What every page ships with today: ADR-0007 point 7, 60 seconds uniform.</summary>
    private const string Shipped = "public, max-age=30, s-maxage=60";

    private static async Task<SiteHarness> StartIngestedAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        return site;
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/about")]
    [InlineData("/quarantine")]
    [InlineData("/leaders/batting")]
    [InlineData("/leaders/pitching")]
    [InlineData($"/games/{SettledGameId}")]
    [InlineData($"/players/{GianelloniId}")]
    [InlineData($"/teams/{SfTeamId}")]
    public async Task EveryPageTypeDeclaresItsOwnFreshness(string path)
    {
        await using var site = await StartIngestedAsync(postgres);

        var response = await site.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Shipped, response.Headers.CacheControl?.ToString());
    }

    /// <summary>
    /// The header is written behind the output cache, so all but the first reader of a page
    /// gets it replayed out of a stored entry rather than freshly written. If output caching
    /// dropped it the site would declare a freshness on a cold page and nothing after it —
    /// invisible from one request, and most requests are not the first.
    /// </summary>
    [Fact]
    public async Task TheDeclarationSurvivesBeingServedFromTheOutputCache()
    {
        await using var site = await StartIngestedAsync(postgres);

        await site.GetAsync("/");
        var replayed = await site.GetAsync("/");

        Assert.Equal(Shipped, replayed.Headers.CacheControl?.ToString());
    }

    /// <summary>
    /// The site said nothing about caching HTML before this, and that is still the answer
    /// for anything that isn't a page: a path nobody taught the rule about is left uncached
    /// rather than cached at a guess.
    /// </summary>
    [Theory]
    [InlineData("/sitemap.xml")]
    [InlineData("/robots.txt")]
    [InlineData("/health")]
    public async Task NonPageResponsesDeclareNothing(string path)
    {
        await using var site = await StartIngestedAsync(postgres);

        var response = await site.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(response.Headers.CacheControl);
    }

    /// <summary>
    /// A 404 is not a page with a lifetime. It matters more than it looks: a mistyped
    /// player id cached at the edge would answer a real one for the same URL later.
    /// </summary>
    [Fact]
    public async Task AMissingSubjectDeclaresNothing()
    {
        await using var site = await StartIngestedAsync(postgres);

        var response = await site.GetAsync("/players/nosuchplayer");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(response.Headers.CacheControl);
    }

    [Fact]
    public async Task AGameStillToBePlayedIsLive()
    {
        await using var site = await StartIngestedAsync(postgres);
        var notStarted = await site.QueryAsync(db => db.Games.AsNoTracking()
            .Where(g => !g.Status.StartsWith("Final"))
            .Select(g => g.ProviderId).FirstAsync());

        Assert.Equal(FreshnessTier.Live, await TierAsync(site, $"/games/{notStarted}"));
    }

    /// <summary>
    /// The nine pages the season has settled so far, and the four kinds of page around them
    /// that it has not — including hers, which route shape would have called settled.
    /// </summary>
    [Fact]
    public async Task ASettledGameSettlesItsOwnPageAndNothingElse()
    {
        await using var site = await StartIngestedAsync(postgres);

        Assert.Equal(FreshnessTier.SettledThisSeason, await TierAsync(site, $"/games/{SettledGameId}"));
        Assert.Equal(FreshnessTier.Live, await TierAsync(site, $"/players/{GianelloniId}"));
        Assert.Equal(FreshnessTier.Live, await TierAsync(site, $"/teams/{SfTeamId}"));
        Assert.Equal(FreshnessTier.Live, await TierAsync(site, "/"));
        Assert.Equal(FreshnessTier.Live, await TierAsync(site, "/leaders/batting"));
    }

    /// <summary>
    /// The schedule index turns a game Final on its own clock, ahead of the box score
    /// behind it. Settling is a claim about the league, but the page is a claim about what
    /// the site holds — and what it holds until the box score lands is an empty one.
    /// </summary>
    [Fact]
    public async Task AGameWhoseBoxscoreHasNotArrivedIsNotSettled()
    {
        await using var site = await StartIngestedAsync(postgres);
        var unread = await site.QueryAsync(db => db.Games.AsNoTracking()
            .Where(g => g.Status.StartsWith("Final") && g.BoxscoreSnapshotKey == null)
            .Select(g => g.ProviderId).FirstAsync());

        Assert.Equal(FreshnessTier.Live, await TierAsync(site, $"/games/{unread}"));
    }

    /// <summary>
    /// A suspended game is finished on a later date (#49), and we do not know whether the
    /// provider clears the flag when it is. Over-excluding costs a short lifetime; guessing
    /// the other way would settle a game still being played.
    /// </summary>
    [Fact]
    public async Task ASuspendedGameIsNotSettled()
    {
        await using var site = await StartIngestedAsync(postgres);
        await site.ExecuteAsync(async db =>
            (await db.Games.SingleAsync(g => g.ProviderId == SettledGameId)).IsSuspended = true);

        Assert.Equal(FreshnessTier.Live, await TierAsync(site, $"/games/{SettledGameId}"));
    }

    /// <summary>
    /// A disagreement used to unsettle the game it was recorded against, on the grounds
    /// that its numbers were being held back until a corrected snapshot arrived. Since
    /// ADR-0011 nothing is held back: the lines it names publish the league's own figures,
    /// which is the league's business finished and not this site's reading of it — and
    /// settledness is a claim about the first (CONTEXT.md, "Settled").
    ///
    /// What can still move those figures is a change to this site's parser, and that is
    /// true of every clean game too; it ships as a deploy, and a deploy can purge
    /// (ADR-0007, decision four).
    /// </summary>
    [Fact]
    public async Task AGameThatDisagreesIsStillSettled()
    {
        await using var site = await StartIngestedAsync(postgres);
        await site.ExecuteAsync(async db =>
        {
            var game = await db.Games.SingleAsync(g => g.ProviderId == SettledGameId);
            game.QuarantineReasons = ["Boston's hits disagree: ours 8, theirs 9"];
        });

        Assert.Equal(FreshnessTier.SettledThisSeason, await TierAsync(site, $"/games/{SettledGameId}"));
    }

    /// <summary>
    /// The point of the whole mechanism: nothing is edited in September, the last game
    /// going final widens every tier on the site at once.
    /// </summary>
    [Fact]
    public async Task TheSeasonGoingFinalSettlesTheWholeSite()
    {
        await using var site = await StartIngestedAsync(postgres);
        await site.ExecuteAsync(async db =>
        {
            foreach (var game in await db.Games.ToListAsync())
            {
                game.Status = "Final";
                // The site has to have read them, not only the league to have played them.
                game.BoxscoreSnapshotKey ??= $"rest/boxscores/{game.ProviderId}-final.json";
            }
        });

        foreach (var path in new[]
        {
            $"/games/{SettledGameId}", $"/players/{GianelloniId}", $"/teams/{SfTeamId}",
            "/", "/leaders/batting", "/leaders/pitching", "/quarantine",
        })
            Assert.Equal(FreshnessTier.SettledSeasonOver, await TierAsync(site, path));
    }

    /// <summary>
    /// A club's page is its whole year, and the feed files the postseason as a season of
    /// its own under a second id for the club (docs/api-recon.md caveat 55, #235). A
    /// regular season played out does not settle a page that still has Series A game 1 on
    /// it, final on the schedule but its box score not yet read.
    /// </summary>
    [Fact]
    public async Task AClubsPostseasonStillToBeReadKeepsItsPageLive()
    {
        await using var site = await StartIngestedAsync(postgres);
        await site.ExecuteAsync(async db =>
        {
            foreach (var game in await db.Games.ToListAsync())
            {
                game.Status = "Final";
                game.BoxscoreSnapshotKey ??= $"rest/boxscores/{game.ProviderId}-final.json";
            }
        });
        await site.IngestGamesIndexAsync("games-index-5x0sxr7m1ntzd1z4-20260919T235354Z.json");

        Assert.Equal(FreshnessTier.Live, await TierAsync(site, $"/teams/{SfTeamId}"));
    }

    /// <summary>
    /// A site that has read nothing yet has settled nothing. Without this the empty-set
    /// answer would be "all settled" and a freshly deployed site would hand the edge its
    /// longest window over an empty league.
    /// </summary>
    [Fact]
    public async Task AnEmptySiteHasSettledNothing()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        Assert.Equal(FreshnessTier.Live, await TierAsync(site, "/"));
    }

    private static async Task<FreshnessTier> TierAsync(SiteHarness site, string path)
    {
        var freshness = await site.QueryAsync(db =>
            new PageFreshnessSource(db).ForAsync(path, CancellationToken.None));

        Assert.NotNull(freshness);
        return freshness.Value.Tier;
    }
}
