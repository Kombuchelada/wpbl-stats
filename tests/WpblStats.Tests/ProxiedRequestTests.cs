using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// In production nothing reaches the site directly: Cloudflare's edge terminates the
/// public TLS, Caddy terminates the origin's, and the web container only ever sees plain
/// HTTP on an internal address (issue #41). Every URL the site emits about itself —
/// canonical links, Open Graph, the sitemap — is built from the request, so behind that
/// pair of proxies the site has to believe the forwarded scheme and host rather than the
/// socket it was handed.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ProxiedRequestTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";

    /// <summary>The headers Caddy puts on a request it forwards to the web container.</summary>
    private static readonly (string Name, string Value)[] Forwarded =
    [
        ("X-Forwarded-Proto", "https"),
        ("X-Forwarded-Host", "wpblstats.com"),
    ];

    [Fact]
    public async Task AProxiedPage_CanonicalisesToThePublicHttpsUrl()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        var html = await site.GetPageAsync("/leaders/batting", Forwarded);

        Assert.Contains("<link rel=\"canonical\" href=\"https://wpblstats.com/leaders/batting\"", html);
        Assert.Contains("content=\"https://wpblstats.com/leaders/batting\"", html);
    }

    [Fact]
    public async Task AProxiedSitemap_ListsPublicHttpsUrls()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        var xml = await site.GetPageAsync("/sitemap.xml", Forwarded);

        Assert.Contains("<loc>https://wpblstats.com/leaders/batting</loc>", xml);
        Assert.DoesNotContain("<loc>http://", xml);
    }

    /// <summary>
    /// The proxy hop is the only thing in front of the site, so a request that arrives
    /// without those headers is served on its own terms rather than guessed about — the
    /// dev stack, and the health probe, are exactly that request.
    /// </summary>
    [Fact]
    public async Task AnUnproxiedPage_CanonicalisesToTheHostItWasAskedFor()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        var html = await site.GetPageAsync("/leaders/batting");

        Assert.Contains("<link rel=\"canonical\" href=\"http://localhost/leaders/batting\"", html);
    }
}
