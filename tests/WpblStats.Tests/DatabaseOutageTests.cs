using System.Net;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// What a reader gets when the database is gone. The error page is the one page whose job
/// is to be shown when something else has already failed, so it is the one page that has to
/// survive the failure it explains — and it very nearly did not: the output cache's key is
/// a database read taken in front of the whole pipeline, including in front of the
/// re-execution of <c>/Error</c>, and a throw there is rethrown as the original exception
/// and answered as a bare empty 500 (issue #182).
/// </summary>
/// <remarks>
/// Production, unlike the rest of the suite: <c>UseExceptionHandler</c> is registered only
/// outside Development, so a Development host answers a throw by surfacing it and this test
/// would be asserting on a pipeline the deployed site does not run.
/// </remarks>
[Collection(PostgresCollection.Name)]
public sealed class DatabaseOutageTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";

    [Fact]
    public async Task APageThatCannotQuery_StillAnswersWithTheLaidOutErrorPage()
    {
        await using var site = await SiteHarness.StartAsync(postgres, environment: "Production");
        await site.IngestGamesIndexAsync(GamesSnapshot);

        // The site is serving: the outage has to be walked into rather than started from.
        Assert.Contains("data-disclaimer", await site.GetHomePageAsync());

        await site.TakeTheDatabaseAwayAsync();

        // A page nobody has asked for yet, so there is nothing cached to answer with and
        // the request has to reach queries that cannot run. Its sibling test covers the
        // reader who asks for a page that *is* cached.
        using var response = await site.GetAsync("/leaders/batting");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);

        // A page, not a status code: the layout renders, which means the request got past
        // the cache key, through the exception handler and into a component. The footer is
        // the sharper half of the claim — QuarantineNotice queries the database from inside
        // it and degrades rather than failing, so its presence says the whole page survived
        // the outage and not merely the first half of it.
        // #183 gave this page real copy, so its <title> is no longer the framework's.
        // Assert on the page's own marker instead, which is what identifies it.
        Assert.Contains("data-error", body);
        Assert.Contains("data-disclaimer", body);
    }

    [Fact]
    public async Task APageAlreadyCached_IsStillServedDuringTheOutage()
    {
        await using var site = await SiteHarness.StartAsync(postgres, environment: "Production");
        await site.IngestGamesIndexAsync(GamesSnapshot);

        // Cached under the data version this ingest left behind. A hit is answered by the
        // output cache itself, so nothing below it — the page's queries, the freshness
        // read — is reached, and the one read in front of it is the cache key.
        var warm = await site.GetHomePageAsync();
        Assert.Contains("data-game-id", warm);

        await site.TakeTheDatabaseAwayAsync();

        // Keyed on the last version read rather than on a sentinel: the version cannot have
        // moved while the database it lives in is unreachable, so the pages filed under it
        // are still the site's answer, and a reader who arrives now gets one instead of the
        // error page (issue #182).
        using var response = await site.GetAsync("/");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("data-game-id", body);
    }
}
