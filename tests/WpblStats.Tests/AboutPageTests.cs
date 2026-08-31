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
    /// value neither record holds — ADR-0005 holds explaining a line apart from correcting
    /// one, and only the explaining half was ever built — so the page has to say outright
    /// that a line can stay the league's for good, rather than leave a reader expecting
    /// someone to go in and fix it (#78).
    /// </summary>
    [Fact]
    public async Task AboutPage_SaysALineCanStayTheLeaguesForGood_AndPromisesNoHandCorrection()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var html = await site.GetPageAsync("/about");

        Assert.Contains("stay the league's indefinitely", html);

        // Matched loosely because the promise this replaced is a shape, not a phrase: it
        // read "corrected by hand" and "a hand correction", and either spelling of it is
        // unbacked until something implements one.
        Assert.DoesNotMatch(
            new Regex(@"hand[- ]correct|correct\w*\b[^.<]{0,30}\bby hand", RegexOptions.IgnoreCase),
            html);
    }

    /// <summary>
    /// The claim this page makes about where a number came from is the site's honesty
    /// claim, and ADR-0011 narrowed it: not every number is rebuilt and proved any more.
    /// What replaces it has to be exactly as strong as the notice delivers — <strong>per
    /// page, not per figure</strong> — because this is the one piece of copy in the epic
    /// that is a promise rather than a description, and a page that over-promises here is
    /// worse than one that says nothing (#170).
    /// </summary>
    [Fact]
    public async Task AboutPage_PromisesPageLevelDisclosure_AndNotPerFigureMarking()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        // Whitespace-collapsed, because every phrase asserted below is a sentence rather
        // than a token and the source wraps them wherever the column runs out. Matching the
        // raw markup would make reflowing a paragraph a test failure, which teaches the
        // next person to reflow the assertion instead of reading it.
        var prose = Regex.Replace(await site.GetPageAsync("/about"), @"\s+", " ");

        // The two kinds a number can be, and the weaker verb on which of the two is said.
        Assert.Contains("rebuilt from the play-by-play and proved", prose);
        Assert.Contains("publishes the league's own figures", prose);
        Assert.Contains("per page, not per figure", prose);

        // And the cost of that stated rather than glossed: a figure lifted out of its page
        // leaves the notice behind. ADR-0011 records it as a known limit, so the page that
        // makes the promise is the page that has to own it.
        Assert.Contains("carry no marker", prose);

        // The claim the ADR retired, in either of the two shapes it was ever written in.
        Assert.DoesNotMatch(
            new Regex(@"[Ee]very (stat line|number)[^.<]{0,40}\b(is|was) rebuilt"),
            prose);
    }

    [Fact]
    public async Task HomePage_LinksTheAboutPage_FromNavIntroAndFooter()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var html = await site.GetPageAsync("/");

        Assert.Equal(3, Regex.Matches(html, "href=\"/about\"").Count);
    }
}
