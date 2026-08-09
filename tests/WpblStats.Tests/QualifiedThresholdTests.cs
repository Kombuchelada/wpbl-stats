using WpblStats.Core.Domain;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The seam-1 suite for the per-player qualification denominator (#82): archived payloads
/// through the real ingestor into real Postgres, read back off the rendered leaderboards.
/// The rule itself is pinned in <see cref="QualificationTests"/>; what is proven here is
/// that both boards apply it, each to its own stat family.
///
/// The fixture is the SF@BOS final replayed a week later under a synthetic game id, with
/// two official stats tampered: Whitmore's batting hits and Schroder's pitching hits. So
/// the rematch publishes for everyone except those two lines, and each board has one
/// player whose bar is a game shorter than her teammates'.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class QualifiedThresholdTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string RematchSnapshot = "games-index-rematch.json";
    private const string RematchBoxscore = "boxscore-corrupted-rematch-thresholds.json";
    private const string RematchGameId = "x2026rematchx0001";

    private const string WhitmoreId = "5htcb87cbshse09e";
    private const string DayBedardId = "psexfbwrg9daflgp";
    private const string SchroderId = "1d8hclall8bo0ux0";
    private const string GianelloniId = "v3d0akr1chosb9hc";

    /// <summary>Both games count in the standings, so every team here has played two.</summary>
    private const int TeamGames = 2;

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
    public async Task AHitterWhoseGameWasWithheld_IsMeasuredAgainstTheGamesWePublishedForHer()
    {
        await using var site = await StartWithRematchAsync(postgres);

        var html = await site.GetPageAsync("/leaders/batting");

        // Whitmore batted five times in the game that proved and her rematch batting is
        // withheld, so her season total is 5 PA against a bar of one game, 3.1.
        var whitmore = HtmlAssert.TableRow(html, "data-leaderboard-player-id", WhitmoreId);
        Assert.Equal("5", HtmlAssert.Cells(whitmore)[3]);
        Assert.Contains($"/quarantine#{RematchGameId}", whitmore);

        // The uniform bar the site used to apply is 6.2 PA over two team games, which she
        // is short of. She is on this board only because of the subtraction #82 added.
        Assert.False(Qualification.BatterQualifies(5, TeamGames));
    }

    [Fact]
    public async Task AHitterWhoSimplyBattedLittle_IsStillMeasuredAgainstEveryTeamGame()
    {
        await using var site = await StartWithRematchAsync(postgres);

        var html = await site.GetPageAsync("/leaders/batting");

        // Day-Bedard came to the plate three times in each game and nothing of hers was
        // withheld: six proved plate appearances, short of the 6.2 her team's two games
        // ask for. More published PA than Whitmore and off the board all the same, which
        // is the rule — a thin season is hers, a withheld game is ours.
        Assert.Equal("6", HtmlAssert.Cells(
            HtmlAssert.TableRow(await site.GetPageAsync("/leaders/batting?players=all"), "data-leaderboard-player-id", DayBedardId))[3]);
        Assert.DoesNotContain($"data-leaderboard-player-id=\"{DayBedardId}\"", html);

        // And a teammate with nothing withheld keeps the full bar rather than inheriting
        // Whitmore's: Gianelloni qualifies on ten plate appearances, not on a reduced one.
        Assert.Contains($"data-leaderboard-player-id=\"{GianelloniId}\"", html);
        Assert.DoesNotContain($"/quarantine#{RematchGameId}",
            HtmlAssert.TableRow(html, "data-leaderboard-player-id", GianelloniId));
    }

    [Fact]
    public async Task APitcherWhoseGameWasWithheld_IsMeasuredOnHerOwnFamilysGames()
    {
        await using var site = await StartWithRematchAsync(postgres);

        var html = await site.GetPageAsync("/leaders/pitching");

        // Schroder threw an inning in the game that proved and her rematch pitching is
        // withheld: 1.0 IP against one game's bar of 1.0, which she meets exactly.
        var schroder = HtmlAssert.TableRow(html, "data-leaderboard-player-id", SchroderId);
        Assert.Equal("1.0", HtmlAssert.Cells(schroder)[3]);
        Assert.Contains($"/quarantine#{RematchGameId}", schroder);

        // Two team games would ask 2.0 IP of her, and she has half of it.
        Assert.False(Qualification.PitcherQualifies(3, TeamGames));

        // Her batting was published in both games, so the boards do not borrow each
        // other's subtraction: nothing on the batting board says her total is short.
        var batting = await site.GetPageAsync("/leaders/batting?players=all");
        Assert.DoesNotContain($"/quarantine#{RematchGameId}",
            HtmlAssert.TableRow(batting, "data-leaderboard-player-id", SchroderId));
    }

    [Fact]
    public async Task EachBoardSaysItsBarIsShorterForAPlayerWeWithheld()
    {
        await using var site = await StartWithRematchAsync(postgres);

        // The bar is stated in prose above each board, and it stopped being uniform. The
        // sentence has to carry the exception or the board claims a threshold it does not
        // apply — the same claim that made this a defect rather than a footnote.
        Assert.Contains("less any game the site withheld her batting from",
            await site.GetPageAsync("/leaders/batting"));
        Assert.Contains("less any game the site withheld her pitching from",
            await site.GetPageAsync("/leaders/pitching"));
    }
}
