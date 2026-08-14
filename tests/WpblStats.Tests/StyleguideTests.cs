using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// /styleguide is an operator page: reviewable in production, invisible to search.
/// It is deliberately not in SeoTests.PageTypes — that suite asserts canonical and
/// OpenGraph tags, which a noindex operator page should not emit.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class StyleguideTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Styleguide_Renders_WithNoindex_AndStaysOutOfTheSitemap()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var html = await site.GetPageAsync("/styleguide");
        Assert.Contains("<meta name=\"robots\" content=\"noindex\"", html);
        Assert.DoesNotContain("rel=\"canonical\"", html);

        // Both token tiers, the type scale, and the spacing scale are on the page.
        Assert.Contains("--grass-600", html);
        Assert.Contains("--batting-accent", html);
        Assert.Contains("--text-muted", html);
        Assert.Contains("--text-h1", html);
        Assert.Contains("--text-stat", html);
        Assert.Contains("--space-3xs", html);
        Assert.Contains("--space-xl", html);
        Assert.Contains("--measure-prose", html);
        Assert.Contains("--measure-pairs", html);

        // Both legends are patterns, so both are on the page: the stat legend and the
        // pitch legend that replaced the play list's title attributes (#84).
        Assert.Contains("data-stat-legend", html);
        Assert.Contains("data-pitch-legend", html);
        Assert.Contains("Swinging strike", html);

        // The unofficial disclaimer footer, like every other page.
        Assert.Contains("data-disclaimer", html);

        var sitemap = await site.GetPageAsync("/sitemap.xml");
        Assert.DoesNotContain("styleguide", sitemap);
    }
}
