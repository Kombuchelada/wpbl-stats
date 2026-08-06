using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class AboutPageTests(PostgresFixture postgres)
{
    /// <summary>
    /// The about page is static — it renders against an empty database. It tells the
    /// data story at the nature level (captured verbatim, archived, traceable) without
    /// ever naming the provider, and discloses that the standings order is this site's
    /// presentational choice.
    /// </summary>
    [Fact]
    public async Task AboutPage_TellsTheDataStory_WithoutNamingTheProvider()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var html = await site.GetPageAsync("/about");

        Assert.Contains("data-about", html);
        Assert.Contains("recorded verbatim", html);
        Assert.Contains("not official statistics", html);
        Assert.Contains("href=\"/quarantine\"", html);
        Assert.DoesNotContain("Presto", html);

        // The contact address is load-bearing: a typo here silently severs the one
        // route readers have for reporting a wrong number.
        Assert.Contains("mailto:voting_wheeler9v@icloud.com", html);
    }

    [Fact]
    public async Task HomePage_LinksTheAboutPage_FromNavIntroAndFooter()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var html = await site.GetPageAsync("/");

        Assert.Equal(3, Regex.Matches(html, "href=\"/about\"").Count);
    }
}
