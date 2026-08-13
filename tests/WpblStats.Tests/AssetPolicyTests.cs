using System.Net;
using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// Every asset a page asks the browser for is served. A page whose markup is perfect and
/// whose stylesheet 500s renders as unstyled text, and nothing else in the suite would
/// notice: a missing subresource costs no status code on the page itself, throws no
/// exception, and leaves the HTML assertions everywhere else passing.
/// </summary>
/// <remarks>
/// <see cref="CssPolicyTests"/> already resolves the stylesheet links, because the rules it
/// enforces need the CSS text. This covers the rest of what the head asks for — the icons,
/// the scripts, and the self-hosted font files, which are referenced from inside the CSS and
/// so appear in no page's markup at all.
/// <para>
/// What this cannot see is the difference between how the site is built and how it is run.
/// Blazor's scoped-CSS bundle and <c>blazor.web.js</c> are generated assets: the static-asset
/// manifest resolves them out of the build's intermediate output in Development and out of
/// <c>wwwroot</c> in Production, and only <c>dotnet publish</c> puts them there. So running a
/// build output with <c>ASPNETCORE_ENVIRONMENT</c> unset serves the page and 500s those two,
/// which looks exactly like the site losing its styling and is not a defect in it. This host
/// is a build output too, and the assertions below hold here because the test host runs as
/// Development. Catching that one needs a request against the thing that was actually
/// deployed, which is a smoke check on the deploy path rather than a test.
/// </para>
/// </remarks>
[Collection(PostgresCollection.Name)]
public sealed class AssetPolicyTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string LaNyBoxscore = "boxscore-8alsgvzc90ypwphl-20260803T164856Z.json";
    private const string PlayerDirectory = "wp-players-20260805T190528Z.json";

    /// <summary>Every page type, one representative URL each — as <see cref="CssPolicyTests"/> lists them.</summary>
    private static readonly string[] PageTypes =
    [
        "/",
        "/about",
        "/leaders/batting",
        "/leaders/pitching",
        "/games/qk2oug9ikob2a1hl",
        "/players/v3d0akr1chosb9hc",
        "/teams/vhubhz8li07tmgq8",
        "/quarantine",
        "/styleguide",
    ];

    private static async Task<SiteHarness> StartFullyIngestedAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        await site.IngestBoxscoreAsync(LaNyBoxscore);
        await site.IngestPlayerDirectoryAsync(PlayerDirectory);
        return site;
    }

    [Fact]
    public async Task EverySubresource_OnEveryPageType_IsServed()
    {
        await using var site = await StartFullyIngestedAsync(postgres);

        foreach (var path in PageTypes)
        {
            var urls = await site.GetSubresourceUrlsAsync(path);

            // A page that asks for nothing is the failure this would otherwise miss: it means
            // the head stopped emitting its links, and every url below would then be vacuous.
            Assert.NotEmpty(urls);
            foreach (var url in urls)
            {
                var response = await site.GetAsync(url);
                Assert.True(response.StatusCode == HttpStatusCode.OK,
                    $"{path} asks the browser for {url}, which answered {(int)response.StatusCode}.");
            }
        }
    }

    [Fact]
    public async Task EveryPageType_AsksForItsStylesheetsAndItsScripts()
    {
        // Without this the test above passes on a page that has quietly stopped linking one
        // of the two: an empty set of scripts is served perfectly.
        await using var site = await StartFullyIngestedAsync(postgres);

        foreach (var path in PageTypes)
        {
            var urls = await site.GetSubresourceUrlsAsync(path);

            Assert.Contains(urls, url => url.EndsWith(".css", StringComparison.Ordinal));
            Assert.Contains(urls, url => url.EndsWith(".js", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task EveryFontTheStylesheetsReference_IsServed()
    {
        // The faces are self-hosted (ADR-0004), and they are named from inside `@font-face`
        // rather than from any page — so a renamed or dropped .woff2 is invisible to every
        // other assertion here, and the site falls back to a system face without complaint.
        await using var site = await StartFullyIngestedAsync(postgres);

        var references = (await site.GetStylesheetsAsync("/"))
            .SelectMany(sheet => Regex.Matches(sheet.Body, """url\(\s*["']?(/[^"')]+)["']?\s*\)"""))
            .Select(match => match.Groups[1].Value)
            .Distinct()
            .ToList();

        Assert.NotEmpty(references);
        foreach (var url in references)
        {
            var response = await site.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.OK,
                $"A stylesheet references {url}, which answered {(int)response.StatusCode}.");
        }
    }

    /// <summary>
    /// Every asset says how long it may be kept. The edge rule that absorbs the scanner
    /// 404s (#99) covers every extension-bearing path, assets included, and hands the edge
    /// nothing but the origin's own answer — so an asset that arrived headerless would take
    /// Cloudflare's default TTL instead, which is the trap /health, /sitemap.xml and
    /// /robots.txt are named in terraform/cache.tf to avoid. MapStaticAssets sets these,
    /// and this is that claim demonstrated rather than asserted in a comment.
    /// </summary>
    [Fact]
    public async Task EveryAssetSaysHowLongItMayBeKept()
    {
        await using var site = await StartFullyIngestedAsync(postgres);

        var urls = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in PageTypes)
            urls.UnionWith(await site.GetSubresourceUrlsAsync(path));
        urls.UnionWith((await site.GetStylesheetsAsync("/"))
            .SelectMany(sheet => Regex.Matches(sheet.Body, """url\(\s*["']?(/[^"')]+)["']?\s*\)"""))
            .Select(match => match.Groups[1].Value));

        Assert.NotEmpty(urls);
        foreach (var url in urls)
        {
            var response = await site.GetAsync(url);
            Assert.True(response.Headers.CacheControl is not null,
                $"{url} is served with no Cache-Control, so the edge would cache it at a guess.");
        }
    }
}
