using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Derived;
using WpblStats.Core.Domain;
using WpblStats.Data;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The seam-1 suite for per-player withholding (#80): archived payloads through the real
/// ingestor into real Postgres, read back off the rendered page. What is proven here is
/// the thing the unit-level report cannot show — that a game the site quarantines can
/// still publish most of itself, and that a reader of the parts it does publish is told
/// what is missing.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class WithheldLineTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    // The same SF@BOS final replayed a week later under a synthetic game id, with one
    // official stat tampered: Whitmore's pitching SO 1 → 2. So the rematch holds exactly
    // one disagreement, it names her, and it is about her pitching.
    private const string RematchSnapshot = "games-index-rematch.json";
    private const string RematchBoxscore = "boxscore-corrupted-whitmore-rematch.json";
    private const string RematchGameId = "x2026rematchx0001";

    // The same final with a team total tampered instead: Boston's hits 2 → 3. Nobody's
    // line in particular disagrees, so nothing in the game may be published.
    private const string TeamTotalBoxscore = "boxscore-corrupted-team-hits.json";
    private const string SfBosGameId = "qk2oug9ikob2a1hl";

    private const string WhitmoreId = "5htcb87cbshse09e";
    private const string GianelloniId = "v3d0akr1chosb9hc";

    /// <summary>The clean SF@BOS final, then the rematch whose one disagreement is Whitmore's pitching.</summary>
    private static async Task<SiteHarness> StartWithRematchAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        await site.IngestGamesIndexAsync(RematchSnapshot);
        await site.IngestBoxscoreAsync(RematchBoxscore);
        return site;
    }

    [Fact]
    public async Task ADiscrepancyThatNamesAPlayer_LeavesEveryOtherLineInTheGamePublished()
    {
        await using var site = await StartWithRematchAsync(postgres);

        // Gianelloni shares the rematch with Whitmore and reconciles exactly. Under
        // game-scoped quarantine her line went down with Whitmore's; it no longer does.
        var gianelloni = await site.GetPageAsync($"/players/{GianelloniId}");
        HtmlAssert.TableRow(gianelloni, "data-log-game-id", RematchGameId);

        // Whitmore's own batting reconciles in that game too, and the atom is one family
        // of one player's line — so her bat publishes while her arm does not.
        var whitmore = await site.GetPageAsync($"/players/{WhitmoreId}");
        Assert.Contains($"data-log-game-id=\"{RematchGameId}\"",
            HtmlAssert.Table(whitmore, "data-batting-log"));
        Assert.DoesNotContain($"data-log-game-id=\"{RematchGameId}\"",
            HtmlAssert.Table(whitmore, "data-pitching-log"));
    }

    [Fact]
    public async Task ASeasonPitchingLineShortAGame_SaysSoOnTheTableItIsShortOn()
    {
        await using var site = await StartWithRematchAsync(postgres);

        var html = await site.GetPageAsync($"/players/{WhitmoreId}");

        // One of her two starts is published, and the page says the other is missing
        // rather than leaving a reader to infer she only pitched once.
        Assert.Equal(
            ["1", "3.0", "1", "1", "0", "2", "1", "0.00", "1.00"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-season-pitching")));
        Assert.Contains("data-season-pitching-withheld=\"1\"", html);
        Assert.Contains("one game", html);

        // And it says it once, about that table only. Her batting is complete across both
        // games and provably so; a second marker anywhere on the page would be claiming
        // otherwise, which is the asymmetry this is a marker for rather than a banner.
        Assert.Single(Regex.Matches(html, "-withheld"));
        Assert.Equal("2", HtmlAssert.Cells(HtmlAssert.Table(html, "data-season-batting"))[0]);
    }

    [Fact]
    public async Task AProvenSeasonLine_ClaimsNothingIsMissing()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);

        var html = await site.GetPageAsync($"/players/{WhitmoreId}");

        Assert.Contains("data-season-pitching", html);
        Assert.DoesNotContain("data-season-pitching-withheld", html);
    }

    [Fact]
    public async Task APlayerWhoNeverBatted_IsShortNothing()
    {
        // The subtraction on its own is too eager. A boxscore lists everyone in uniform,
        // so a player who never came to the plate has an official batting line of all
        // zeros and derives none — she is "official without derived" in every game she
        // sat through, and none of it was withheld from her. Read straight off the module
        // rather than a page, because a page shows her nothing either way.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);

        var withheld = await site.QueryAsync(async db =>
        {
            var game = await db.Games.AsNoTracking().SingleAsync(g => g.ProviderId == SfBosGameId);
            var derived = await db.DerivedBattingLines.AsNoTracking()
                .Where(l => l.GameId == game.Id).Select(l => l.PlayerId).ToListAsync();

            // The players this is about: on the card, and absent from the rebuilt lines
            // because they took no part in a play. If the game ever stops producing any,
            // the assertion below has nothing left to prove and should fail here first.
            var benched = await db.BattingLines.AsNoTracking()
                .Where(l => l.GameId == game.Id && !derived.Contains(l.PlayerId))
                .Select(l => l.PlayerId)
                .ToListAsync();
            Assert.NotEmpty(benched);

            var found = new List<Game>();
            foreach (var playerId in benched)
                found.AddRange(
                    await WithheldLines.ForPlayerAsync(db, playerId, game.SeasonId, StatFamily.Batting));
            return found;
        });

        Assert.Empty(withheld);
    }

    [Fact]
    public async Task ADiscrepancyThatNamesNoPlayer_StillWithholdsEveryLineInTheGame()
    {
        // The safety property the whole change rests on. A team total that will not add
        // up says the narrative was not understood; there is no line to single out,
        // because any of them could be the wrong one.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(TeamTotalBoxscore);

        var html = await site.GetPageAsync($"/players/{GianelloniId}");

        Assert.DoesNotContain("data-season-batting", html);
        Assert.DoesNotContain($"data-log-game-id=\"{SfBosGameId}\"", html);
        Assert.Contains($"data-quarantined-game-id=\"{SfBosGameId}\"", await site.GetPageAsync("/quarantine"));
    }
}
