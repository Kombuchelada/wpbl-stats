using System.Net;
using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The file an answer engine reads to learn what this site is (issue #185). Its links are
/// asserted against the running site rather than against a string, so a page that moves
/// fails here rather than sending a citing engine to a 404.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class LlmsTxtTests(PostgresFixture postgres)
{
    [Fact]
    public async Task LlmsTxt_IsMarkdownNamingTheSiteAndSummarisingIt()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var response = await site.GetAsync("/llms.txt");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/markdown", response.Content.Headers.ContentType?.MediaType);
        // Stated rather than left to sniffing: the prose is full of em dashes, and text/*
        // does not default to UTF-8.
        Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
        var llms = await response.Content.ReadAsStringAsync();

        // The convention's shape: an H1 naming the site, then a blockquote summarising it.
        // Everything after that is free-form, so these two are the whole of the format.
        Assert.StartsWith("# WPBL Stats", llms);
        Assert.Contains("\n> Unofficial statistical reference", llms);

        // The disclaimer every page carries in its footer, which a file describing the
        // site to something that will quote it cannot be the one surface to omit.
        Assert.Contains("not affiliated with or endorsed by the", llms);
    }

    /// <summary>
    /// The reason this file exists rather than the sitemap being enough: /about states
    /// that a figure lifted off its page leaves the per-page notice behind. An answer
    /// engine is the consumer that can be handed the caveat directly.
    /// </summary>
    [Fact]
    public async Task LlmsTxt_TellsAnEngineWhatAFigureItQuotesActuallyIs()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var llms = await site.GetPageAsync("/llms.txt");

        // ADR-0011's two kinds, and the fact that the site says which per page.
        Assert.Contains("This site's own line", llms);
        Assert.Contains("The league's own figure", llms);
        Assert.Contains("once per page", llms);

        // Where the games that publish the league's figures are listed, so a citation has
        // somewhere to point.
        Assert.Contains("http://localhost/quarantine", llms);

        // And the thing this site never does, which anything summarising it will otherwise
        // assume it might.
        Assert.Contains("hand-adjusted", llms);

        // Fielding has no line source at all (CONTEXT.md): it is taken and never derived,
        // so "one of two things" would be wrong about it if this were left out.
        Assert.Contains("Fielding", llms);
    }

    /// <summary>
    /// Absolute like the sitemap and robots.txt, and for the same reason (issue #97):
    /// behind two proxies the literal host is <c>web:8080</c>, so a file that hardcoded a
    /// host or emitted relative links would be wrong wherever it was actually served.
    /// </summary>
    [Fact]
    public async Task LlmsTxt_LinksAbsolutelyToPagesTheSiteAnswers()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var llms = await site.GetPageAsync("/llms.txt");

        var links = Regex.Matches(llms, @"\]\((?<url>[^)]+)\)").Select(m => m.Groups["url"].Value).ToArray();
        Assert.NotEmpty(links);

        foreach (var link in links)
        {
            Assert.StartsWith("http://localhost/", link);
            var response = await site.GetAsync(link["http://localhost".Length..]);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    /// <summary>
    /// The sitemap is the list of entity URLs, and a second one here would be a list to
    /// keep true — 93 URLs today, more with every game played.
    /// </summary>
    [Fact]
    public async Task LlmsTxt_PointsAtTheSitemapRatherThanEnumeratingEntityPages()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var llms = await site.GetPageAsync("/llms.txt");

        Assert.Contains("http://localhost/sitemap.xml", llms);
        Assert.DoesNotContain($"http://localhost/players/{SampleSite.GianelloniId}", llms);
        Assert.DoesNotContain($"http://localhost/games/{SampleSite.GameId}", llms);
    }
}
