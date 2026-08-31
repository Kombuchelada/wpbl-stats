using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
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
/// two official stats tampered: Whitmore's batting hits and Schroder's pitching hits. Since
/// ADR-0011 those two lines publish the league's figures rather than publishing nothing, so
/// the subtraction #82 built has nothing left to subtract and every player on both boards
/// is measured against every game her team played. The module is left standing for issue
/// #171; what is pinned here is that no bar is quietly shortened by it.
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

    /// <summary>
    /// Her rematch batting could not be proved and now publishes the league's figures, so
    /// both games are in her total and both are in her bar. Before ADR-0011 the game came
    /// out of both, and she was on this board on a bar of one game.
    /// </summary>
    [Fact]
    public async Task AHitterWhoseLineIsTheLeagues_IsMeasuredAgainstEveryTeamGame()
    {
        await using var site = await StartWithRematchAsync(postgres);

        var all = await site.GetPageAsync("/leaders/batting?players=all");
        var plateAppearances = int.Parse(
            HtmlAssert.Cells(HtmlAssert.TableRow(all, "data-leaderboard-player-id", WhitmoreId))[3]);

        // Her published total, not the proved one: the rematch is in it.
        Assert.Equal(
            await site.QueryAsync(db => db.PublishedBattingLines
                .Include(l => l.Player)
                .Where(l => l.Player!.ProviderId == WhitmoreId)
                .SumAsync(l => l.PlateAppearances)),
            plateAppearances);

        // And the full bar decides whether she is on the qualified board — the uniform
        // rule, applied to her exactly as it is to a teammate with nothing to explain.
        Assert.Equal(
            Qualification.BatterQualifies(plateAppearances, TeamGames),
            (await site.GetPageAsync("/leaders/batting"))
                .Contains($"data-leaderboard-player-id=\"{WhitmoreId}\""));

        // The rematch is disclosed, and only at the page level (#170). Her row carries no
        // marker, because there is no hole beside her figure to mark — the game is in her
        // total, published from the league's box score.
        Assert.DoesNotContain("data-row-withheld", all);
        Assert.Equal(1, Regex.Matches(all, "data-league-figures").Count);
        Assert.Contains($"/quarantine#{RematchGameId}", all);
    }

    [Fact]
    public async Task AHitterWhoSimplyBattedLittle_IsStillMeasuredAgainstEveryTeamGame()
    {
        await using var site = await StartWithRematchAsync(postgres);

        var html = await site.GetPageAsync("/leaders/batting");

        // Day-Bedard came to the plate three times in each game: six plate appearances,
        // short of the 6.2 her team's two games ask for.
        Assert.Equal("6", HtmlAssert.Cells(
            HtmlAssert.TableRow(await site.GetPageAsync("/leaders/batting?players=all"), "data-leaderboard-player-id", DayBedardId))[3]);
        Assert.DoesNotContain($"data-leaderboard-player-id=\"{DayBedardId}\"", html);

        // And a teammate on the same bar makes it: Gianelloni qualifies on ten plate
        // appearances over the same two team games.
        Assert.Contains($"data-leaderboard-player-id=\"{GianelloniId}\"", html);
    }

    /// <summary>The pitching mirror: her rematch inning is the league's, and it counts.</summary>
    [Fact]
    public async Task APitcherWhoseLineIsTheLeagues_IsMeasuredOnEveryTeamGame()
    {
        await using var site = await StartWithRematchAsync(postgres);

        var all = await site.GetPageAsync("/leaders/pitching?players=all");
        var schroder = HtmlAssert.TableRow(all, "data-leaderboard-player-id", SchroderId);

        // Both appearances, where before ADR-0011 the board showed the one that proved.
        Assert.Equal("2.0", HtmlAssert.Cells(schroder)[3]);

        Assert.Equal(
            Qualification.PitcherQualifies(6, TeamGames),
            (await site.GetPageAsync("/leaders/pitching"))
                .Contains($"data-leaderboard-player-id=\"{SchroderId}\""));

        Assert.DoesNotContain("data-row-withheld", all);
        Assert.Equal(1, Regex.Matches(all, "data-league-figures").Count);
        Assert.Contains($"/quarantine#{RematchGameId}", all);
    }

    /// <summary>
    /// Each board still states its own family's bar, and the bar is uniform again. The
    /// clause the sentence used to carry — "less any game the site withheld her batting
    /// from" — named a subtraction ADR-0011 left with nothing to subtract, so it described
    /// an exception the board does not apply. #170 took it out; the module behind it goes
    /// with #171.
    /// </summary>
    [Fact]
    public async Task EachBoardStatesItsOwnFamilysBar_WithNothingSubtractedFromIt()
    {
        await using var site = await StartWithRematchAsync(postgres);

        var batting = await site.GetPageAsync("/leaders/batting");
        var pitching = await site.GetPageAsync("/leaders/pitching");

        Assert.Contains("PA", batting);
        Assert.Contains("IP", pitching);
        Assert.Contains("per game her team has played", batting);
        Assert.Contains("per game her team has played", pitching);

        Assert.DoesNotContain("less any game", batting);
        Assert.DoesNotContain("less any game", pitching);
    }
}
