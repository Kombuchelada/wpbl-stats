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

    /// <summary>
    /// The page may not promise more than the pipeline does. Nothing here supplies a
    /// value the derivation could not — ADR-0005 holds explaining a withheld line apart
    /// from correcting one, and only the explaining half was ever built — so the page
    /// has to say outright that a line can stay withheld for good, rather than leave a
    /// reader expecting someone to go in and fix it (#78).
    /// </summary>
    [Fact]
    public async Task AboutPage_SaysALineCanStayWithheldForGood_AndPromisesNoHandCorrection()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var html = await site.GetPageAsync("/about");

        Assert.Contains("withheld indefinitely", html);

        // Matched loosely because the promise this replaced is a shape, not a phrase: it
        // read "corrected by hand" and "a hand correction", and either spelling of it is
        // unbacked until something implements one.
        Assert.DoesNotMatch(
            new Regex(@"hand[- ]correct|correct\w*\b[^.<]{0,30}\bby hand", RegexOptions.IgnoreCase),
            html);
    }

    [Fact]
    public async Task HomePage_LinksTheAboutPage_FromNavIntroAndFooter()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var html = await site.GetPageAsync("/");

        Assert.Equal(3, Regex.Matches(html, "href=\"/about\"").Count);
    }
}
