using System.Net;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// <c>HEAD</c> on the site's own pages. #59 taught <c>/health</c> the method one route at a
/// time; every Razor component route went on answering <c>405</c>, which tells a
/// link-checker or a preview-fetcher that the URL is broken rather than that the method is
/// unsupported — 255 of them over the eight measured days (issue #98).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class HeadRequestTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    private const string SettledGameId = "qk2oug9ikob2a1hl";
    private const string SfTeamId = "vhubhz8li07tmgq8";
    private const string GianelloniId = "v3d0akr1chosb9hc";

    private static async Task<SiteHarness> StartIngestedAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        return site;
    }

    /// <summary>
    /// Every route shape the sitemap advertises, because those are the URLs the fetchers
    /// that lead with <c>HEAD</c> are given.
    /// </summary>
    [Theory]
    [InlineData("/")]
    [InlineData("/about")]
    [InlineData("/leaders/batting")]
    [InlineData("/leaders/pitching")]
    [InlineData($"/games/{SettledGameId}")]
    [InlineData($"/players/{GianelloniId}")]
    [InlineData($"/teams/{SfTeamId}")]
    [InlineData("/sitemap.xml")]
    [InlineData("/robots.txt")]
    public async Task EveryPageAnswersHead(string path)
    {
        await using var site = await StartIngestedAsync(postgres);

        var response = await site.HeadAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>
    /// The point of the method: headers, no body. Kestrel suppresses the body itself for a
    /// request it can see is a <c>HEAD</c>, but this pipeline hands the router a <c>GET</c>,
    /// so the discarding is the site's own job and is asserted here rather than assumed.
    /// </summary>
    [Fact]
    public async Task AHeadResponseCarriesNoBody()
    {
        await using var site = await StartIngestedAsync(postgres);

        var response = await site.HeadAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// A <c>HEAD</c> is meant to answer questions about the <c>GET</c>, so the headers a
    /// crawler makes its decision on have to be the same ones — the freshness ADR-0007 has
    /// the page compute for itself above all, since the edge caches on it.
    /// </summary>
    [Fact]
    public async Task AHeadResponseCarriesTheHeadersTheGetWouldHave()
    {
        await using var site = await StartIngestedAsync(postgres);

        var head = await site.HeadAsync("/");
        var get = await site.GetAsync("/");

        Assert.Equal(get.Headers.CacheControl?.ToString(), head.Headers.CacheControl?.ToString());
        Assert.Equal(get.Content.Headers.ContentType?.ToString(), head.Content.Headers.ContentType?.ToString());
    }

    /// <summary>
    /// The rewrite happens ahead of the output cache, so a <c>HEAD</c> and a <c>GET</c> of
    /// the same page share one entry. That is only safe if what gets stored is the whole
    /// response: a bodiless entry written by a link-checker's probe would be served to every
    /// reader afterwards, which is a blank page for the site's most-read URL.
    /// </summary>
    [Fact]
    public async Task AHeadDoesNotPoisonTheOutputCacheForTheGetBehindIt()
    {
        await using var site = await StartIngestedAsync(postgres);

        await site.HeadAsync("/");
        var html = await site.GetPageAsync("/");

        Assert.Contains("</html>", html);
    }

    /// <summary>
    /// A URL that isn't one still isn't one. The reason the 405 mattered is that it was the
    /// wrong answer about the URL, and answering 200 to everything would be the same mistake
    /// pointing the other way.
    /// </summary>
    [Fact]
    public async Task HeadOnAPathThatIsNotAPageIsStillNotFound()
    {
        await using var site = await StartIngestedAsync(postgres);

        var response = await site.HeadAsync("/players/no-such-player");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>
    /// The abandoned-entry redirect runs on the rewritten request like everything else, so a
    /// crawler probing an old sitemap URL with <c>HEAD</c> is told where the game went
    /// (issue #16) rather than being handed the empty page.
    /// </summary>
    [Fact]
    public async Task HeadOnASupersededBoxscoreStillRedirects()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync("games-index-20260809T222506Z.json");

        var response = await site.HeadWithoutRedirectsAsync("/games/kjjb80bc5thdl7x0");

        Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
        Assert.Equal("/games/uqnlzivjhyjg4cj9", response.Headers.Location?.ToString());
    }

    /// <summary>
    /// A <c>HEAD</c> on a static asset is the request a cache-warmer or a monitor makes, and
    /// its whole answer is the headers — the length above all, which the file middleware
    /// declares before the site discards the bytes it describes.
    /// </summary>
    [Fact]
    public async Task HeadOnAStaticAssetReportsItsLength()
    {
        await using var site = await StartIngestedAsync(postgres);
        var asset = (await site.GetSubresourceUrlsAsync("/"))[0];

        var response = await site.HeadAsync(asset);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Content.Headers.ContentLength > 0,
            $"HEAD {asset} declared no length");
    }
}
