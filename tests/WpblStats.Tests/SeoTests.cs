using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class SeoTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string LaNyBoxscore = "boxscore-8alsgvzc90ypwphl-20260803T164856Z.json";

    private const string GameId = "qk2oug9ikob2a1hl";
    private const string SfTeamId = "vhubhz8li07tmgq8";
    private const string GianelloniId = "v3d0akr1chosb9hc";
    private const string BenitesId = "6fn9036v8jpxmptb";

    /// <summary>Every reference page type, one representative URL each.</summary>
    private static readonly string[] PageTypes =
    [
        "/",
        "/leaders/batting",
        "/leaders/batting?sort=ops&dir=desc&players=all",
        "/leaders/pitching",
        $"/games/{GameId}",
        $"/players/{GianelloniId}",
        $"/teams/{SfTeamId}",
        "/quarantine",
    ];

    private static async Task<SiteHarness> StartFullyIngestedAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        await site.IngestBoxscoreAsync(LaNyBoxscore);
        return site;
    }

    [Fact]
    public async Task Sitemap_CoversEveryPlayerTeamGameAndLeaderboardUrl()
    {
        await using var site = await StartFullyIngestedAsync(postgres);

        var xml = await site.GetPageAsync("/sitemap.xml");

        Assert.Contains("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">", xml);
        foreach (var path in new[]
        {
            "/", "/leaders/batting", "/leaders/pitching",
            $"/games/{GameId}", $"/players/{GianelloniId}", $"/players/{BenitesId}", $"/teams/{SfTeamId}",
        })
            Assert.Contains($"<loc>http://localhost{path}</loc>", xml);

        // 3 fixed URLs + 4 teams + 55 players + 32 games.
        Assert.Equal(94, Regex.Matches(xml, "<loc>").Count);
    }

    [Fact]
    public async Task EveryPageType_EmitsCanonicalUrlAndOpenGraphTags()
    {
        await using var site = await StartFullyIngestedAsync(postgres);

        foreach (var path in PageTypes)
        {
            var html = await site.GetPageAsync(path);
            var canonical = path == "/" ? "/" : path.Replace("&", "&amp;");
            Assert.Contains($"<link rel=\"canonical\" href=\"http://localhost{canonical}\"", html);
            Assert.Contains("property=\"og:title\"", html);
            Assert.Contains("property=\"og:description\"", html);
            Assert.Contains($"property=\"og:url\"", html);
        }
    }

    [Fact]
    public async Task EveryPageType_CarriesTheUnofficialDisclaimerFooter()
    {
        await using var site = await StartFullyIngestedAsync(postgres);

        foreach (var path in PageTypes)
        {
            var html = await site.GetPageAsync(path);
            Assert.Contains("data-disclaimer", html);
            Assert.Contains("not affiliated with or endorsed by the Women's Pro Baseball", html);
        }
    }

    [Fact]
    public async Task EveryPageType_ReferencesNoExternalOriginResources()
    {
        await using var site = await StartFullyIngestedAsync(postgres);

        foreach (var path in PageTypes)
        {
            var html = await site.GetPageAsync(path);
            foreach (var url in ResourceUrls(html))
                Assert.False(
                    url.StartsWith("http://") || url.StartsWith("https://") || url.StartsWith("//"),
                    $"{path} references external resource {url}");
        }
    }

    [Fact]
    public async Task HomePage_ShowsLeagueLeadersStrip()
    {
        await using var site = await StartFullyIngestedAsync(postgres);

        var html = await site.GetHomePageAsync();

        Assert.Contains("data-leaders-strip", html);

        // Benites leads AVG at 1.000 (alphabetical over the tied Lahners) and the tile
        // links to her page and into the sorted leaderboard.
        var avg = Regex.Match(html, """<li data-leader="avg".*?</li>""", RegexOptions.Singleline).Value;
        Assert.Contains($"href=\"/players/{BenitesId}\"", avg);
        Assert.Contains("Denae Benites", avg);
        Assert.Contains("1.000", avg);
        Assert.Contains("/leaders/batting?sort=avg&amp;dir=desc", avg);

        Assert.Contains("<li data-leader=\"era\"", html);
    }

    /// <summary>
    /// Every URL the page asks the browser to fetch: scripts, all link elements except
    /// the canonical annotation, images and media, and inline style url() references.
    /// </summary>
    private static IEnumerable<string> ResourceUrls(string html)
    {
        foreach (Match tag in Regex.Matches(html, "<(script|link|img|source|iframe|object|embed|video|audio)\\b[^>]*>"))
        {
            if (tag.Groups[1].Value == "link" && tag.Value.Contains("rel=\"canonical\""))
                continue;
            var url = Regex.Match(tag.Value, "(?:src|href|data)=\"([^\"]+)\"");
            if (url.Success)
                yield return url.Groups[1].Value;

            // srcset holds comma-separated "url descriptor" candidates — every one fetches.
            var srcset = Regex.Match(tag.Value, "srcset=\"([^\"]+)\"");
            if (srcset.Success)
                foreach (var candidate in srcset.Groups[1].Value.Split(','))
                    yield return candidate.Trim().Split(' ')[0];
        }

        foreach (Match url in Regex.Matches(html, @"url\(\s*['""]?([^'"")\s]+)"))
            yield return url.Groups[1].Value;

        foreach (Match import in Regex.Matches(html, @"@import\s+(?:url\()?\s*['""]?([^'"")\s;]+)"))
            yield return import.Groups[1].Value;
    }
}
