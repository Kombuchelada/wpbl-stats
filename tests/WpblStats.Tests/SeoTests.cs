using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class SeoTests(PostgresFixture postgres)
{
    private const string GameId = SampleSite.GameId;
    private const string SfTeamId = SampleSite.SfTeamId;
    private const string GianelloniId = SampleSite.GianelloniId;
    private const string BenitesId = SampleSite.BenitesId;

    /// <summary>New York Heights — Benites' team in the sample site's second box score.</summary>
    private const string NyTeamId = "fttth861nft1j2s7";

    /// <summary>
    /// Every reference page type, one representative URL each. Two departures from
    /// <see cref="SampleSite.PageTypes"/>, both about what this suite asserts: a sorted,
    /// show-all leaderboard is a distinct canonical URL, and /styleguide is deliberately
    /// out — it carries noindex and no canonical, which is what StyleguideTests checks.
    /// </summary>
    private static readonly string[] PageTypes =
    [
        .. SampleSite.PageTypes.Where(path => path != "/styleguide"),
        "/leaders/batting?sort=ops&dir=desc&players=all",
    ];

    [Fact]
    public async Task Sitemap_CoversEveryPlayerTeamGameAndLeaderboardUrl()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var xml = await site.GetPageAsync("/sitemap.xml");

        Assert.Contains("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">", xml);
        foreach (var path in new[]
        {
            "/", "/about", "/players", "/leaders/batting", "/leaders/pitching",
            $"/games/{GameId}", $"/players/{GianelloniId}", $"/players/{BenitesId}", $"/teams/{SfTeamId}",
        })
            Assert.Contains($"<loc>http://localhost{path}</loc>", xml);

        // 5 fixed URLs + 4 teams + 55 players + 30 games — the snapshot's other two entries
        // are ones the provider abandoned at first pitch, whose box scores redirect to the
        // games that were played rather than carrying content of their own (issue #16).
        Assert.Equal(94, Regex.Matches(xml, "<loc>").Count);
    }

    /// <summary>
    /// Each URL carries the date the provider last said its subject changed (issue #177),
    /// along the reach <see cref="WpblStats.Web.Freshness.PageSubject"/> already decided
    /// for freshness: a game page follows its own game, a team page its team's games, and a
    /// player page the whole league. /about is copy and gets none rather than an invented
    /// one, which is also what pins that a missing clock is omitted and never guessed.
    /// </summary>
    [Fact]
    public async Task Sitemap_DatesEachUrlByWhatItsPageDrawsOn()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var xml = await site.GetPageAsync("/sitemap.xml");

        // The provider's two clocks on the games the site holds, superseded entries left
        // out of both the sitemap and this — nothing renders them (ADR-0006).
        var clocks = await site.QueryAsync(async db => await db.Games.AsNoTracking()
            .Where(g => g.SupersededByGameId == null)
            .Select(g => new
            {
                g.ProviderId,
                Home = g.HomeTeam!.ProviderId,
                Away = g.AwayTeam!.ProviderId,
                g.SourceUpdatedAt,
                g.BoxscoreUpdatedAt,
            })
            .ToListAsync());

        string Stamp(DateTimeOffset moment) =>
            moment.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture);

        var league = clocks
            .SelectMany(g => new[] { g.SourceUpdatedAt, g.BoxscoreUpdatedAt })
            .Where(moment => moment is not null).Max(moment => moment!.Value);

        // The two box scores the sample site ingests are the only games with a boxscore
        // clock at all, so the league's newest is one of theirs and is strictly newer than
        // any schedule row's — which is what makes the game assertions below distinguishing
        // rather than every URL agreeing by accident.
        Assert.Equal(2, clocks.Count(g => g.BoxscoreUpdatedAt is not null));

        var sfGame = clocks.Single(g => g.ProviderId == GameId);
        var sfGameNewest = new[] { sfGame.SourceUpdatedAt!.Value, sfGame.BoxscoreUpdatedAt!.Value }.Max();
        var sfTeamNewest = clocks
            .Where(g => g.Home == SfTeamId || g.Away == SfTeamId)
            .SelectMany(g => new[] { g.SourceUpdatedAt, g.BoxscoreUpdatedAt })
            .Where(moment => moment is not null).Max(moment => moment!.Value);

        foreach (var (path, expected) in new (string, DateTimeOffset)[]
        {
            ("/", league),
            ("/leaders/batting", league),
            ("/leaders/pitching", league),
            ($"/players/{GianelloniId}", league),
            ($"/players/{BenitesId}", league),
            ($"/teams/{SfTeamId}", sfTeamNewest),
            ($"/games/{GameId}", sfGameNewest),
        })
            Assert.Contains(
                $"<loc>http://localhost{path}</loc><lastmod>{Stamp(expected)}</lastmod>",
                Regex.Replace(xml, @">\s+<", "><"));

        // Every URL but /about, which is copy: a deploy changes it, so it is listed with no
        // date rather than with today's. Sitemap.cs carries why the one live number on it
        // does not earn it one.
        Assert.Equal(93, Regex.Matches(xml, "<lastmod>").Count);
        Assert.DoesNotContain("<loc>http://localhost/about</loc><lastmod>",
            Regex.Replace(xml, @">\s+<", "><"));
    }

    /// <summary>
    /// The origin's own robots.txt, which until #97 was a 404 that Cloudflare answered on
    /// the site's behalf with 1,248 bytes of boilerplate carrying no operative line and no
    /// <c>Sitemap:</c>. What matters here is that the sitemap is advertised at all, and
    /// that the crawler position the ticket decided is the one served.
    /// </summary>
    [Fact]
    public async Task RobotsTxt_AdvertisesTheSitemapAndStatesTheDecidedCrawlerPosition()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var response = await site.GetAsync("/robots.txt");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        var robots = await response.Content.ReadAsStringAsync();

        // Nothing is disallowed: every page here is a reference page meant to be found.
        Assert.Contains("User-agent: *", robots);
        Assert.Contains("Allow: /", robots);
        Assert.DoesNotContain("Disallow:", robots);

        // search and ai-input yes, ai-train no — the position decided in issue #97. It is
        // a stated position rather than an enforced one: `Content-Signal` is a Cloudflare
        // extension with no standing in RFC 9309, so what a crawler actually obeys here is
        // `Allow:` and `Sitemap:`. Asserted anyway, because saying it is the point.
        Assert.Contains("Content-Signal: search=yes, ai-input=yes, ai-train=no", robots);

        // Absolute, per the sitemap protocol, and built from the request like every other
        // URL the site emits — so it is right wherever the site is served from.
        Assert.Contains("Sitemap: http://localhost/sitemap.xml", robots);

        // And the advertised URL is one the site actually answers: the point of the line.
        var sitemap = await site.GetAsync("/sitemap.xml");
        Assert.Equal(HttpStatusCode.OK, sitemap.StatusCode);
    }

    [Fact]
    public async Task EveryPageType_EmitsCanonicalUrlAndOpenGraphTags()
    {
        await using var site = await SampleSite.StartAsync(postgres);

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
        await using var site = await SampleSite.StartAsync(postgres);

        foreach (var path in PageTypes)
        {
            var html = await site.GetPageAsync(path);
            Assert.Contains("data-disclaimer", html);
            Assert.Contains("not affiliated with or endorsed by the Women's Pro Baseball", html);
        }
    }

    /// <summary>
    /// One origin, with exactly one kind of exception: the images this site deliberately
    /// hotlinks from the league rather than copying — a player's portrait (#33) and a
    /// club's mark (#74). The exception is carved by role rather than by host, so the
    /// league moving their CDN doesn't fail this, while a stylesheet, script, or font
    /// quietly arriving from elsewhere still does.
    /// </summary>
    [Fact]
    public async Task EveryPageType_ReferencesNoExternalOriginResources_ExceptTheHotlinkedImages()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var hotlinked = 0;
        foreach (var path in PageTypes)
        {
            var html = await site.GetPageAsync(path);
            foreach (var (tag, url) in ResourceUrls(html))
            {
                if (!url.StartsWith("http://") && !url.StartsWith("https://") && !url.StartsWith("//"))
                    continue;

                Assert.True(IsHotlinkedImage(tag), $"{path} references external resource {url}");
                // Hotlinking is a decision about where a copy of their artwork lives, so
                // it may not be quietly downgraded to plaintext on the way.
                Assert.StartsWith("https://", url, StringComparison.Ordinal);
                hotlinked++;
            }
        }

        // The page types above include a player who has a portrait, so an image that
        // stopped rendering altogether cannot pass this test by referencing nothing. Club
        // marks are not in this count: they arrive with the league's team records, which
        // this sample site deliberately does not ingest (TeamCrestTests covers them).
        Assert.Equal(1, hotlinked);
    }

    /// <summary>
    /// Crawlers that ignore <c>&lt;base href="/"&gt;</c> resolve a path-relative asset URL
    /// against the current directory, so on a nested route like <c>/leaders/batting</c> a
    /// stylesheet emitted as <c>css/base.css</c> is fetched from <c>/leaders/css/base.css</c>
    /// and 404s — which is what GPTBot and ClaudeBot were doing to every reference page
    /// (#58). A browser can't show the bug, so this asserts on the emitted HTML. The
    /// fingerprint check rides along because the obvious fix, asking the asset collection
    /// for <c>"/css/base.css"</c>, is a silent miss: it hands back the key unfingerprinted.
    /// </summary>
    [Fact]
    public async Task EveryPageType_EmitsRootRelativeAssetUrls_ThatKeepTheirFingerprint()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var fingerprinted = 0;
        foreach (var path in PageTypes)
        {
            var html = await site.GetPageAsync(path);
            foreach (var (tag, url) in ResourceUrls(html))
            {
                if (IsHotlinkedImage(tag) || url.StartsWith("data:", StringComparison.Ordinal))
                    continue;

                Assert.StartsWith("/", url, StringComparison.Ordinal);

                // css/base.a1b2c3d4e5.css, and WpblStats.Web.a1b2c3d4e5.styles.css for the
                // scoped bundle — the pipeline's 10-character content hash, one segment in
                // from the extension in the first case and two in the second.
                if (url.EndsWith(".css", StringComparison.Ordinal) || url.EndsWith(".js", StringComparison.Ordinal))
                {
                    Assert.Matches(@"\.[a-z0-9]{10}\.", url);
                    fingerprinted++;
                }
            }
        }

        // Every page carries the seven global stylesheets, the scoped-CSS bundle, the
        // Blazor script and the two deferred ones, so a page that stopped emitting its
        // assets altogether cannot pass by asserting over nothing.
        Assert.Equal(11 * PageTypes.Length, fingerprinted);
    }

    /// <summary>
    /// Carved by the images' own test hooks rather than by their classes: a test that
    /// asserts on a class is the thing docs/agents/styling.md forbids, and the exception
    /// this rule needs is about the role — a portrait, a club's mark — which is exactly
    /// what the hook names.
    /// </summary>
    private static bool IsHotlinkedImage(string tag) =>
        tag.StartsWith("<img", StringComparison.Ordinal) &&
        (tag.Contains("data-player-portrait") || tag.Contains("data-team-crest"));

    [Fact]
    public async Task HomePage_ShowsLeagueLeadersStrip()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var html = await site.GetHomePageAsync();

        Assert.Contains("data-leaders-strip", html);

        // Benites leads AVG at 1.000 (alphabetical over the tied Lahners) and the tile
        // links to her page and into the sorted leaderboard.
        var avg = LeaderTile(html, "avg");
        Assert.Contains($"href=\"/players/{BenitesId}\"", avg);
        Assert.Contains("Denae Benites", avg);
        Assert.Contains("1.000", avg);
        Assert.Contains("/leaders/batting?sort=avg&amp;dir=desc", avg);

        Assert.Matches("<li[^>]*data-leader=\"era\"", html);
    }

    /// <summary>
    /// A name and a figure place nobody who does not already know the rosters, so every
    /// tile names the team as well (#70). It is the team the rest of the site attributes
    /// her to — the one on her season line, which is the team of her most recent game —
    /// so a tile and her leaderboard row cannot disagree about who she plays for.
    /// </summary>
    [Fact]
    public async Task HomePage_NamesTheTeamEachLeaderPlaysFor()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var html = await site.GetHomePageAsync();

        Assert.Contains($"data-leader-team=\"{NyTeamId}\"", LeaderTile(html, "avg"));
        Assert.Contains("New York Heights", LeaderTile(html, "avg"));

        // Every tile, not only the one the assertions above name: a leader with no team on
        // her card is the whole complaint, and six tiles are cheap to check.
        Assert.Equal(
            Regex.Matches(html, "<li[^>]*data-leader=\"").Count,
            Regex.Matches(html, "data-leader-team=\"").Count);
    }

    private static string LeaderTile(string html, string key)
    {
        var match = Regex.Match(html, $"""<li[^>]*data-leader="{key}".*?</li>""", RegexOptions.Singleline);
        Assert.True(match.Success, $"No league-leaders tile found for {key}");
        return match.Value;
    }

    /// <summary>
    /// Every URL the page asks the browser to fetch: scripts, all link elements except
    /// the canonical annotation, images and media, and inline style url() references.
    /// </summary>
    private static IEnumerable<(string Tag, string Url)> ResourceUrls(string html)
    {
        foreach (Match tag in Regex.Matches(html, "<(script|link|img|source|iframe|object|embed|video|audio)\\b[^>]*>"))
        {
            if (tag.Groups[1].Value == "link" && tag.Value.Contains("rel=\"canonical\""))
                continue;
            var url = Regex.Match(tag.Value, "(?:src|href|data)=\"([^\"]+)\"");
            if (url.Success)
                yield return (tag.Value, url.Groups[1].Value);

            // srcset holds comma-separated "url descriptor" candidates — every one fetches.
            var srcset = Regex.Match(tag.Value, "srcset=\"([^\"]+)\"");
            if (srcset.Success)
                foreach (var candidate in srcset.Groups[1].Value.Split(','))
                    yield return (tag.Value, candidate.Trim().Split(' ')[0]);
        }

        // Inline styles and stylesheet imports have no tag to attribute them to, and no
        // exception either: nothing on this site may fetch CSS or a font off-origin.
        foreach (Match url in Regex.Matches(html, @"url\(\s*['""]?([^'"")\s]+)"))
            yield return ("<style>", url.Groups[1].Value);

        foreach (Match import in Regex.Matches(html, @"@import\s+(?:url\()?\s*['""]?([^'"")\s;]+)"))
            yield return ("<style>", import.Groups[1].Value);
    }
}
