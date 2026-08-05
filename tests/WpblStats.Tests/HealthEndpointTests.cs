using System.Net;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The probe the container healthcheck and the external uptime monitor hit (issue #41).
/// It answers on the site's own terms — no database read, no rendering — so that "the
/// process is serving" and "the archive has data in it" stay separate questions: an
/// empty database is a site with nothing to show, not a site to restart.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class HealthEndpointTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Health_AnswersOkOnASiteWithAnEmptyDatabase()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var response = await site.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", (await response.Content.ReadAsStringAsync()).Trim());
    }

    /// <summary>
    /// UptimeRobot probes with <c>HEAD</c> and only falls back to <c>GET</c> when that is
    /// refused, so a <c>GET</c>-only route bought a permanent 405 in the zone's error
    /// breakdown — noise in the one place you look during an outage (issue #59).
    /// </summary>
    [Fact]
    public async Task Health_AnswersAHeadProbeWithoutForcingAGetFallback()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var response = await site.HeadAsync("/health");

        // Only the status: whether a body comes back is Kestrel's call, not the route's, and
        // the in-memory test server doesn't model the suppression — it hands back "ok" here
        // where Kestrel writes the headers and nothing else. Checked out of band with
        // `curl -sS -I`, which is also the post-deploy check on the issue.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>An operations endpoint is not a page: crawlers have no business there.</summary>
    [Fact]
    public async Task Health_IsNotListedInTheSitemap()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var xml = await site.GetPageAsync("/sitemap.xml");

        Assert.DoesNotContain("/health", xml);
    }
}
