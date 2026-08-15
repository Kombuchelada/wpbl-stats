using System.Net;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class PlayerPageTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string SfBosGameId = "qk2oug9ikob2a1hl";

    private const string GianelloniId = "v3d0akr1chosb9hc";
    private const string WhitmoreId = "5htcb87cbshse09e";

    /// <summary>
    /// Samantha Gutierrez, a substitute in the SF@BOS final: an official batting line of
    /// explicit zeros, no plate appearance in any play, and so no line of ours beside it.
    /// The control case for #83 — nothing was withheld from her, and the sentence the
    /// page has always shown her is true.
    /// </summary>
    private const string GutierrezId = "0unpm1ekzapebqws";

    /// <summary>
    /// The same final with Gutierrez's <c>hitting</c> block removed, so she is on the card
    /// and on no stat line at all. The provider does publish players this way — the four
    /// unidentified names in this very boxscore carry no block either — and it is the one
    /// state the page can say nothing more about than that there is nothing yet.
    /// </summary>
    private const string CardedWithoutALineBoxscore = "boxscore-carded-without-a-line.json";

    private static async Task<SiteHarness> StartWithFinalAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        return site;
    }

    [Fact]
    public async Task PlayerPage_ShowsBioSeasonLineAndGameLog()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/players/{GianelloniId}");

        Assert.Contains("<h1>Amanda Gianelloni</h1>", html);
        Assert.Contains("#5 · Bats R · Throws R · San Francisco Firebells", WebUtility.HtmlDecode(html));

        // Season line: G PA AB R H 2B 3B HR RBI BB SO SB CS AVG OBP SLG OPS — the same
        // values the leaderboard shows.
        var seasonTable = HtmlAssert.Table(html, "data-season-batting");
        Assert.Equal(
            ["1", "5", "5", "1", "3", "0", "0", "0", "3", "0", "1", "1", "0", ".600", ".600", ".600", "1.200"],
            HtmlAssert.Cells(seasonTable));

        // One game-log row, linking to that game's box score.
        var logRow = HtmlAssert.TableRow(html, "data-log-game-id", SfBosGameId);
        Assert.Contains($"href=\"/games/{SfBosGameId}\"", logRow);
        Assert.Equal(
            ["2026-08-02 23:30 UTC", "at Boston Hunters", "5", "1", "3", "0", "0", "0", "3", "0", "1", "1"],
            HtmlAssert.Cells(logRow));
    }

    [Fact]
    public async Task TwoWayPlayer_ShowsBattingAndPitchingSections()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/players/{WhitmoreId}");

        // Whitmore batted second and started the game on the mound.
        Assert.Contains("data-season-batting", html);
        Assert.Equal(
            ["1", "3.0", "1", "1", "0", "2", "1", "0.00", "1.00"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-season-pitching")));
        Assert.Contains("data-pitching-log", html);
    }

    [Fact]
    public async Task LeaderboardAndBoxscore_LinkToPlayerPages()
    {
        await using var site = await StartWithFinalAsync(postgres);

        Assert.Contains($"href=\"/players/{GianelloniId}\"",
            await site.GetPageAsync("/leaders/batting"));
        Assert.Contains($"href=\"/players/{WhitmoreId}\"",
            await site.GetPageAsync("/leaders/pitching"));
        Assert.Contains($"href=\"/players/{GianelloniId}\"",
            await site.GetPageAsync($"/games/{SfBosGameId}"));
    }

    [Fact]
    public async Task UnknownPlayer_Is404()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var response = await site.GetAsync("/players/nobody");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>
    /// The control case the three-way empty state must not blur (#83). She appeared, the
    /// box score says she did nothing at the plate, and the game reconciled exactly — so
    /// the sentence about the field is true of her and nothing was held back.
    /// </summary>
    [Fact]
    public async Task APlayerWhoAppearedAndRecordedNothing_IsStillToldSheAppearedOnlyInTheField()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/players/{GutierrezId}");

        Assert.Contains("data-player-no-stats=\"fielding\"", html);
        Assert.Contains("she has appeared only in the field", html);
        Assert.DoesNotContain("-withheld", html);
        Assert.DoesNotContain("data-season-batting", html);
    }

    /// <summary>
    /// And the case the same sentence was never true of: a player on the card and on no
    /// stat line at all. There is no fielding to point at and no game to reconcile, so
    /// the page says the one thing it knows.
    /// </summary>
    [Fact]
    public async Task APlayerOnNoStatLineAtAll_IsToldOnlyThatThereIsNothingYet()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(CardedWithoutALineBoxscore);

        var html = await site.GetPageAsync($"/players/{GutierrezId}");

        Assert.Contains("data-player-no-stats=\"none\"", html);
        Assert.DoesNotContain("appeared only in the field", html);
        Assert.DoesNotContain("await reconciliation", html);
        Assert.DoesNotContain("-withheld", html);

        // The game still reconciles — an all-zero line is worth nothing to a team total —
        // so this is a page with nothing on it rather than one with something held back,
        // which is the only reason the two sentences differ.
        Assert.Contains("data-season-batting", await site.GetPageAsync($"/players/{GianelloniId}"));
    }
}
