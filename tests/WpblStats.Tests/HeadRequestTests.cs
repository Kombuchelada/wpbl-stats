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
    /// The whole of what the method promises, on every route the issue names: the headers the
    /// <c>GET</c> would have answered with, and no body. Kestrel suppresses the body itself
    /// for a request it can see is a <c>HEAD</c>, but this pipeline hands the router a
    /// <c>GET</c>, so the discarding is the site's own job and is asserted rather than
    /// assumed — the freshness above all, since ADR-0007 has the edge cache on it.
    /// </summary>
    /// <remarks>
    /// Both requests are made against a warm output cache. A cold page is streamed and
    /// declares no length where a stored one declares its own, so comparing a cold response
    /// with a warm one would be reading that difference as a difference between the methods.
    /// </remarks>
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
    public async Task AHeadCarriesTheHeadersOfTheGetItAsksAbout_AndNoBody(string path)
    {
        await using var site = await StartIngestedAsync(postgres);
        await site.GetAsync(path);

        var get = await site.GetAsync(path);
        var head = await site.HeadAsync(path);

        Assert.Equal(get.StatusCode, head.StatusCode);
        Assert.Equal(get.Headers.CacheControl?.ToString(), head.Headers.CacheControl?.ToString());
        Assert.Equal(get.Content.Headers.ContentType?.ToString(), head.Content.Headers.ContentType?.ToString());
        Assert.Equal(get.Content.Headers.ContentLength, head.Content.Headers.ContentLength);
        Assert.Equal("", await head.Content.ReadAsStringAsync());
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
    /// declares before the site discards the bytes it describes. It is also the response most
    /// able to escape: a file is sent by a path of its own that a replaced stream would not
    /// catch, and the failure is the whole asset going out on a request that asked for none
    /// of it.
    /// </summary>
    /// <remarks>
    /// Every asset the home page links, discovered from the markup, rather than one picked by
    /// position out of a list the page decides the order of.
    /// </remarks>
    [Fact]
    public async Task HeadOnAStaticAssetReportsItsLengthAndSendsNoFile()
    {
        await using var site = await StartIngestedAsync(postgres);

        foreach (var asset in await site.GetSubresourceUrlsAsync("/"))
        {
            var response = await site.HeadAsync(asset);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Content.Headers.ContentLength > 0,
                $"HEAD {asset} declared no length");
            Assert.Equal("", await response.Content.ReadAsStringAsync());
        }
    }
}
