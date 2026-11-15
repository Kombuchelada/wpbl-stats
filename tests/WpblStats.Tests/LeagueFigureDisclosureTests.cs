using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// ADR-0011's third decision, and issue #170: <strong>disclosure is page-level, not per
/// figure.</strong> A page whose figures include the league's says so once, in a notice;
/// individual figures carry no marker, and neither do leaderboard rows or season totals.
/// <para>
/// The two halves are equally load-bearing and are tested as a pair. A page that says
/// nothing while publishing the league's figures breaks the contract <c>/about</c> makes;
/// a page that marks the figures themselves reintroduces the option the ADR rejected —
/// on a season where most games fall back it turns a leaderboard into mostly marker.
/// </para>
/// <para>
/// The cost the ADR accepted, and which nothing here can test, is that a figure lifted out
/// of its page carries no indication of where it came from. That is recorded as a known
/// limit rather than a gap in this file.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class LeagueFigureDisclosureTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosFinal = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    // Boston's team hits tampered 2 -> 3. Nothing in particular disagrees, so the
    // disagreement names the game and every line in it publishes the league's figures.
    private const string TeamHits = "boxscore-corrupted-team-hits.json";

    // Gianelloni's hits tampered 3 -> 4: one disagreement, naming her, about her batting.
    private const string GianelloniHits = "boxscore-corrupted-gianelloni-hits.json";

    // The same final replayed a week later under a synthetic id, with Whitmore's pitching
    // strikeouts tampered 1 -> 2. One disagreement, naming her, about her pitching — which
    // makes the batting half of the site provably untouched by it.
    private const string RematchSnapshot = "games-index-rematch.json";
    private const string RematchBoxscore = "boxscore-corrupted-whitmore-rematch.json";

    private const string SfBosGameId = "qk2oug9ikob2a1hl";
    private const string GianelloniId = "v3d0akr1chosb9hc";
    private const string WhitmoreId = "5htcb87cbshse09e";
    private const string SanFranciscoId = "vhubhz8li07tmgq8";

    /// <summary>
    /// Every surface built from season totals discloses, because every one of them is
    /// showing the league's figures. The whole game fell back, so there is no page here
    /// that could honestly stay quiet.
    /// </summary>
    [Fact]
    public async Task AGameThatFellBackEntirely_IsDisclosedOnEverySurfaceItsFiguresReach()
    {
        await using var site = await StartAsync(TeamHits);

        foreach (var path in new[]
            {
                "/", "/leaders/batting?players=all", "/leaders/pitching?players=all",
                $"/players/{GianelloniId}", $"/teams/{SanFranciscoId}",
            })
        {
            var html = await site.GetPageAsync(path);
            Assert.Contains("data-league-figures", html);

            // Page-level means once. Not "at least once" — a second notice is the first
            // step back toward marking sections, and then figures.
            Assert.Equal(1, Regex.Matches(html, "data-league-figures").Count);

            // And the notice is the way to the explanation, so it carries the link.
            Assert.Contains($"/quarantine#{SfBosGameId}", html);
        }
    }

    /// <summary>
    /// The other half: a site with nothing to disclose discloses nothing. Without this the
    /// notice could be hardcoded and every assertion above would still pass.
    /// </summary>
    [Fact]
    public async Task AGameProvedInFull_IsDisclosedNowhere()
    {
        await using var site = await StartAsync(SfBosFinal);

        foreach (var path in new[]
            {
                "/", "/leaders/batting?players=all", "/leaders/pitching?players=all",
                $"/players/{GianelloniId}", $"/teams/{SanFranciscoId}", "/quarantine",
            })
        {
            Assert.DoesNotContain("data-league-figures", await site.GetPageAsync(path));
        }
    }

    /// <summary>
    /// Per <em>page</em>, which means the notice has to be computed from what the page
    /// actually shows rather than from the state of the site. The rematch's one
    /// disagreement is Whitmore's pitching, so her page and the pitching board publish the
    /// league's figures while Gianelloni's page and the batting board do not — and a
    /// notice on the second pair would be telling a reader something false about numbers
    /// this site did prove.
    /// </summary>
    [Fact]
    public async Task ThePagesThatSayIt_AreTheOnesWhoseOwnFiguresAreTheLeagues()
    {
        await using var site = await StartWithRematchAsync();

        Assert.Contains("data-league-figures", await site.GetPageAsync($"/players/{WhitmoreId}"));
        Assert.Contains("data-league-figures", await site.GetPageAsync("/leaders/pitching?players=all"));

        Assert.DoesNotContain("data-league-figures", await site.GetPageAsync($"/players/{GianelloniId}"));
        Assert.DoesNotContain("data-league-figures", await site.GetPageAsync("/leaders/batting?players=all"));
    }

    /// <summary>
    /// A page's figures are every id of hers (#227), so its notice is too. Diana Ibarra's
    /// page is her New York id, and New York's game is proved; the game that fell back is
    /// one she played for Los Angeles under the id the feed minted her after the trade —
    /// listed in her log on this page, and counted in her line here, so disclosed here.
    /// </summary>
    [Fact]
    public async Task AFallbackUnderAnotherIdOfHers_IsDisclosedOnHerPage()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync("games-index-20260904T003617Z-000000.json");
        await site.IngestBoxscoreAsync("boxscore-8alsgvzc90ypwphl-20260803T164856Z.json");

        // The Los Angeles at San Francisco final of 08-21 with Los Angeles's team hits
        // tampered 9 -> 10, so the whole game publishes the league's figures.
        await site.IngestBoxscoreAsync("boxscore-corrupted-la-team-hits.json");

        var html = await site.GetPageAsync("/players/moizfkn9dtrm4vno");

        Assert.Contains("data-league-figures", html);
        Assert.Contains("awbrugq1q63c3uph", HtmlAssert.Table(html, "data-batting-log"));
    }

    /// <summary>
    /// The rejected option, asserted as absent. A leaderboard row, a season total and a
    /// game-log row are each a figure, and none of them may carry a marker of its own —
    /// the notice is the whole of the disclosure.
    /// </summary>
    [Fact]
    public async Task NoFigureIsMarkedIndividually()
    {
        await using var site = await StartAsync(TeamHits);

        foreach (var path in new[]
            {
                "/", "/leaders/batting?players=all", $"/players/{GianelloniId}",
                $"/teams/{SanFranciscoId}",
            })
        {
            var html = await site.GetPageAsync(path);

            // The markers #81 built for the withheld era, which #171 deletes. None of them
            // may come back wearing the league's name.
            Assert.DoesNotContain("withheld-marker", html);
            Assert.DoesNotContain("data-row-withheld", html);
            Assert.DoesNotContain("league-figure-marker", html);
        }
    }

    /// <summary>
    /// The successor page: not a list of what is missing, but a list of which games publish
    /// the league's figures and why. The cause prose carries over unchanged (ADR-0005 — it
    /// still explains and never corrects), and the players are named again, because a
    /// reader arriving from a page's notice came to find out whose numbers those are.
    /// </summary>
    [Fact]
    public async Task TheQuarantinePage_ListsWhoseFiguresAreTheLeaguesAndWhy()
    {
        await using var site = await StartAsync(GianelloniHits);

        var html = await site.GetPageAsync("/quarantine");

        Assert.Contains($"data-quarantined-game-id=\"{SfBosGameId}\"", html);
        Assert.Contains("data-league-figure-lines=\"1\"", html);
        Assert.Contains("Amanda Gianelloni", html);

        // The cause, and the evidence under it, both survive.
        Assert.Contains("data-quarantine-cause", html);
        Assert.Contains("derived 3, boxscore 4", html);
    }

    /// <summary>
    /// And it no longer says the thing that stopped being true. The page's own prose was
    /// describing non-publication — "withheld rather than published", "holding a line
    /// back" — which under ADR-0011 describes nothing that happens.
    /// </summary>
    [Fact]
    public async Task TheQuarantinePage_NoLongerSaysAnythingIsHeldBack()
    {
        await using var site = await StartAsync(GianelloniHits);

        var html = await site.GetPageAsync("/quarantine");

        Assert.DoesNotContain("withheld", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("holding", html, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The clean SF@BOS final, then the rematch whose one disagreement is Whitmore's pitching.</summary>
    private async Task<SiteHarness> StartWithRematchAsync()
    {
        var site = await StartAsync(SfBosFinal);
        await site.IngestGamesIndexAsync(RematchSnapshot);
        await site.IngestBoxscoreAsync(RematchBoxscore);
        return site;
    }

    private async Task<SiteHarness> StartAsync(string boxscoreFixture)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(boxscoreFixture);
        return site;
    }
}
