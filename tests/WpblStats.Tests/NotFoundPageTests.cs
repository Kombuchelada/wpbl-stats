using System.Net;
using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// What the origin answers a path it has no page for — the half of #99 that stays as it is.
/// The other half is the edge absorbing the repeats (terraform/cache.tf), which is where
/// the scanner flood is meant to stop; the origin's answer is still the friendly page,
/// because a 404 is a reader-facing surface and mistyped URLs are readers' too.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class NotFoundPageTests(PostgresFixture postgres)
{
    /// <summary>
    /// The paths the eight-day measurement was mostly made of — 2,606 404s, 7.5% of the
    /// zone — plus a plausible reader's typo. All of them re-execute the pipeline and get a
    /// laid-out page, which is what makes each one expensive and is not the thing to fix.
    /// </summary>
    [Theory]
    [InlineData("/wp-admin/install.php")]
    [InlineData("/wp-includes/wlwmanifest.xml")]
    [InlineData("/players/nosuchplayer")]
    [InlineData("/leaders/fielding")]
    public async Task APathWithNoPageBehindItGetsTheFriendlyPage(string path)
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var response = await site.GetAsync(path);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("data-not-found", html);
        // And the layout around it: the reader who mistyped a player id is one click from
        // the site rather than looking at a bare status line.
        Assert.Contains("data-disclaimer", html);
    }

    /// <summary>
    /// Friendly means a page of this site, not the framework template it shipped as (#181):
    /// a title, a top-level heading for <c>Routes.razor</c>'s <c>FocusOnNavigate
    /// Selector="h1"</c> to put focus on, and the ways back in. The likeliest arrival here
    /// is a mistyped or stale player or game id, so a dead end is the wrong answer.
    /// </summary>
    [Fact]
    public async Task TheFriendlyPage_HasAHeadingAndATitle_AndTheWaysBackIn()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var response = await site.GetAsync("/players/nosuchplayer");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Contains("<title>Not found", html);
        Assert.Contains("<h1", html);
        Assert.Contains("href=\"/\"", html);
        Assert.Contains("href=\"/leaders/batting\"", html);
        Assert.Contains("href=\"/leaders/pitching\"", html);
    }

    /// <summary>
    /// And it says what a 404 body re-executed at an arbitrary URL has to say. The status
    /// is the primary signal; <c>noindex</c> is the belt to it. A canonical would be the
    /// opposite of both — an assertion that the mistyped path is the preferred version of
    /// something — so this page deliberately carries no <c>PageMetadata</c>.
    /// </summary>
    [Fact]
    public async Task TheFriendlyPage_IsNoindexAndClaimsNoCanonical()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var response = await site.GetAsync("/players/nosuchplayer");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Matches(new Regex("""<meta name="robots" content="noindex"\s*/?>"""), html);
        Assert.DoesNotContain("rel=\"canonical\"", html);
    }

    /// <summary>
    /// And it still says nothing about its own freshness. How long the edge may hold a 404
    /// is decided per rule in Cloudflare, where a scanner's 404 and a reader's can be told
    /// apart by the shape of the path; a header written here would apply one answer to
    /// both, and would reach the one cache nothing can purge — the browser's — where a
    /// player ingested a minute later would go on 404ing for whoever asked early.
    /// </summary>
    [Theory]
    [InlineData("/wp-admin/install.php")]
    [InlineData("/players/nosuchplayer")]
    public async Task ItDeclaresNoFreshnessOfItsOwn(string path)
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var response = await site.GetAsync(path);

        Assert.Null(response.Headers.CacheControl);
    }
}
