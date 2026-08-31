using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class QuarantineTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string GameId = "qk2oug9ikob2a1hl";
    private const string FinalBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    // The final snapshot with one official stat tampered (Gianelloni's hits 3 → 4), so
    // its derived totals cannot reconcile.
    private const string CorruptedBoxscore = "boxscore-corrupted-gianelloni-hits.json";

    private const string GianelloniId = "v3d0akr1chosb9hc";

    [Fact]
    public async Task MismatchedGame_IsQuarantinedAndListedWithItsDiscrepancy()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(CorruptedBoxscore);

        var html = await site.GetPageAsync("/quarantine");

        Assert.Contains($"data-quarantined-game-id=\"{GameId}\"", html);
        Assert.Contains("Amanda Gianelloni", html);
        Assert.Contains("derived 3, boxscore 4", html);

        // The empty state is what this page renders before _games is assigned, so a response
        // carrying both it and the game above would be a half-rendered page reaching the
        // browser — the failure mode RenderPolicyTests exists to keep unreachable (issue
        // #67). Not a probe of the intermediate render, which a warm connection pool may
        // skip entirely: a tripwire on the response, which streaming rendering trips every
        // time.
        Assert.DoesNotContain("data-quarantine-empty", html);
    }

    [Fact]
    public async Task AListedGame_ExplainsItselfAboveTheEvidence()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(CorruptedBoxscore);

        var html = await site.GetPageAsync("/quarantine");
        var section = Section(html);

        // A section a marker under someone's season total can link straight to. The id is
        // the link target; the data attribute beside it is a test hook and not a URL.
        Assert.Contains($"id=\"{GameId}\"", section);

        // The cause comes first and in prose. This game's discrepancy is a bare comparison,
        // which carries no cause — so the page says that rather than inventing one.
        var cause = section.IndexOf("data-quarantine-cause", StringComparison.Ordinal);
        var evidence = section.IndexOf("data-quarantine-evidence", StringComparison.Ordinal);
        Assert.True(cause >= 0 && cause < evidence, "The cause must be rendered above the evidence.");
        Assert.Contains("has not been established", section);

        // Nobody is named, because nobody is short: under ADR-0011 Gianelloni's batting
        // publishes the league's figures rather than publishing nothing, and the list this
        // page kept of who a game leaves out has nothing to list. Rewriting the page into
        // what it now is — which games publish the league's figures, and why — is #170.
        Assert.DoesNotContain("data-quarantine-players", section);

        // The raw comparisons are kept, demoted beneath the explanation.
        Assert.Contains("derived 3, boxscore 4", section);
    }

    [Fact]
    public async Task CleanGame_IsNotQuarantined()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync("/quarantine");

        Assert.Contains("data-quarantine-empty", html);
        Assert.DoesNotContain("data-quarantined-game-id", html);
    }

    [Fact]
    public async Task TheFooterOfEveryPage_CountsTheGamesHoldingSomethingBackAndLinksToThem()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(CorruptedBoxscore);

        // Not on /quarantine, where a reader already knows: the notice exists for the
        // reader comparing a leaderboard against someone else's numbers.
        var html = await site.GetPageAsync("/leaders/batting");

        // "has stat lines withheld", not "is excluded": the corrupted game publishes every
        // line but Gianelloni's, so a footer claiming the game was held out would be
        // telling a reader something false about the numbers above it (#80).
        var notice = Notice(html);
        Assert.Contains("One game has stat lines", notice);
        Assert.Contains("withheld from season totals and leaderboards", notice);
        Assert.Contains("href=\"/quarantine\"", notice);
    }

    [Fact]
    public async Task TheFooterNotice_ClaimsNothingIsExcludedWhenNothingIs()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync("/leaders/batting");

        var notice = Notice(html);
        Assert.Contains("none are withheld right now", notice);
        Assert.Contains("href=\"/quarantine\"", notice);
    }

    [Fact]
    public async Task AQuarantineIsLoggedOnceWhenItHappens_NotOnEveryLaterSnapshot()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        // The reconciliation watch re-ingests a final game hourly for as many days as
        // the window is long. Logging the quarantine *state* would repeat one event a
        // few hundred times and bury the night it happened, so only the transition is
        // logged — the same snapshot arriving again says nothing new.
        await site.IngestBoxscoreAsync(CorruptedBoxscore, snapshotKey: "rest/boxscore/x/1.json");
        await site.IngestBoxscoreAsync(CorruptedBoxscore, snapshotKey: "rest/boxscore/x/2.json");
        await site.IngestBoxscoreAsync(CorruptedBoxscore, snapshotKey: "rest/boxscore/x/3.json");

        var quarantineErrors = site.Errors.Count(e => e.Contains("QUARANTINED", StringComparison.Ordinal));
        Assert.Equal(1, quarantineErrors);

        // Still quarantined, for all that it only said so once.
        Assert.Contains("data-quarantined-game-id", await site.GetPageAsync("/quarantine"));
    }

    /// <summary>The page's section for the one listed game, so a failure quotes that game only.</summary>
    private static string Section(string html)
    {
        var start = html.IndexOf("<section", StringComparison.Ordinal);
        Assert.True(start >= 0, "No quarantined-game section was rendered.");
        var end = html.IndexOf("</section>", start, StringComparison.Ordinal);
        return html[start..(end + 10)];
    }

    /// <summary>The footer's quarantine paragraph, so a failure quotes what it said.</summary>
    private static string Notice(string html)
    {
        var start = html.IndexOf("<p data-quarantine-notice>", StringComparison.Ordinal);
        Assert.True(start >= 0, "No footer quarantine notice was rendered.");
        var end = html.IndexOf("</p>", start, StringComparison.Ordinal);
        return html[start..(end + 4)];
    }

    [Fact]
    public async Task CorrectedSnapshot_LiftsTheQuarantine()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(CorruptedBoxscore);

        // The provider later serves a corrected snapshot that reconciles.
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync("/quarantine");
        Assert.Contains("data-quarantine-empty", html);
    }
}
