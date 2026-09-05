using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// No published total spans two phases (ADR-0012, issue #213). Phase is in the aggregate
/// key, so a player holds one row per phase she played in, and every read of a season
/// total names the phase it is a total of.
/// </summary>
/// <remarks>
/// What this suite is really pinning is an absence: on the ninth of September the first
/// postseason game goes final and <em>nothing a reader can currently see moves</em>. That
/// is a hard thing to test, because the default behaviour it is guarding against produces
/// no error and no disagreement — just a slightly larger number on a cached page. So every
/// test here takes the same shape: read the page, ingest the postseason game, read the
/// page again, and assert the two readings are the same string.
/// <para>
/// One thing this ticket does not hold still, and the tests say so where it shows. The
/// qualification bar is pro-rated against a per-team completed-game count that still
/// counts every final game whatever its phase, so Series A Game 1 going final doubles the
/// bar for San Francisco and Boston and drops a one-inning reliever off the qualified set.
/// That is #214's to freeze, and it is why the boards here are read with
/// <c>players=all</c> and the leaders strip is compared by figure rather than by name:
/// what #213 can claim is that no postseason figure enters a season total and no
/// postseason line ranks, which is exactly what these assert.
/// </para>
/// </remarks>
[Collection(PostgresCollection.Name)]
public sealed class PostseasonTotalsTests(PostgresFixture postgres)
{
    private const string RegularSeasonSnapshot = "games-index-20260803T031324Z.json";

    /// <summary>The two archived finals the leaderboard suite runs on, and its rosters.</summary>
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    private const string LaNyBoxscore = "boxscore-8alsgvzc90ypwphl-20260803T164856Z.json";

    /// <summary>
    /// Series A as the feed will actually serve it — every flag reading exactly as it
    /// reads on a game in July — so what makes these games postseason is the scheduled
    /// start and nothing else (see <c>GamePhaseTests</c>).
    /// </summary>
    private const string PostseasonUnflagged = "games-index-postseason-unflagged.json";

    /// <summary>The same games with the provider's flags set, for the reclassification.</summary>
    private const string PostseasonFlagged = "games-index-postseason-flagged.json";

    private const string SeriesAGame1Boxscore = "boxscore-postseason.json";
    private const string SeriesAGame1 = "x2026postseason1";

    /// <summary>
    /// She bats in both: 5 AB and 3 H on the third of August, 4 AB and 1 H in Series A
    /// Game 1. So her regular-season line is wrong the moment the two are summed together,
    /// and she is the player who has two aggregate rows to hold.
    /// </summary>
    private const string GianelloniId = "v3d0akr1chosb9hc";

    private const string InauguralSeasonId = "c9sgab9f9yx00z75";

    /// <summary>
    /// What the Presto feed calls the season's end: 2026-11-15, two months past the
    /// Championship. Staged as the boundary where a test needs Series A inside the regular
    /// season — the exact wrong answer ADR-0012 rejected, and here the wrong answer a
    /// later snapshot corrects.
    /// </summary>
    private static readonly DateOnly TheFeedsSeasonEndDate = new(2026, 11, 15);

    /// <summary>
    /// The site as it stands on the eighth of September: the schedule, two finals, and no
    /// postseason game anywhere.
    /// </summary>
    private static async Task<SiteHarness> StartWithTheRegularSeasonAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(RegularSeasonSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        await site.IngestBoxscoreAsync(LaNyBoxscore);
        return site;
    }

    /// <summary>Series A Game 1, final, with its lines — the ninth of September.</summary>
    private static async Task PlayTheFirstPostseasonGameAsync(SiteHarness site)
    {
        await site.IngestGamesIndexAsync(PostseasonUnflagged);
        await site.IngestBoxscoreAsync(SeriesAGame1Boxscore);
    }

    [Fact]
    public async Task APostseasonGame_DoesNotMoveASeasonTotal()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);
        var before = await SeasonBattingAsync(site);

        await PlayTheFirstPostseasonGameAsync(site);

        // Her postseason game is in the site now — the classification suite proves it
        // ingested and rendered — and her season line has not moved a column.
        Assert.Equal(GamePhase.Postseason, await PhaseAsync(site, SeriesAGame1));
        Assert.Equal(before, await SeasonBattingAsync(site));

        // And the log under that total counts the same games it does. A row the total did
        // not count reads as an arithmetic error, which is the reason Game's own predicate
        // is shared rather than copied — the phase now travels with it.
        Assert.DoesNotContain($"data-log-game-id=\"{SeriesAGame1}\"", await site.GetPageAsync($"/players/{GianelloniId}"));
    }

    [Fact]
    public async Task APostseasonGame_DoesNotMoveEitherLeaderboard()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);
        var batting = await BoardAsync(site, "/leaders/batting?sort=avg&dir=desc&players=all");
        var pitching = await BoardAsync(site, "/leaders/pitching?sort=era&dir=asc&players=all");

        await PlayTheFirstPostseasonGameAsync(site);

        Assert.Equal(batting, await BoardAsync(site, "/leaders/batting?sort=avg&dir=desc&players=all"));
        Assert.Equal(pitching, await BoardAsync(site, "/leaders/pitching?sort=era&dir=asc&players=all"));
    }

    /// <summary>
    /// The strip on the front page, which links to the boards and so has to agree with
    /// them. Every tile, not a chosen one: what would go wrong here is a figure growing by
    /// a September game, and which stat that happened to is not something a test should
    /// have to guess in advance.
    /// </summary>
    [Fact]
    public async Task APostseasonGame_DoesNotMoveTheHomeLeadersStrip()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);
        var before = await LeadersStripAsync(site);

        await PlayTheFirstPostseasonGameAsync(site);

        Assert.Equal(before, await LeadersStripAsync(site));
    }

    /// <summary>
    /// The other half of the same claim, and the one no page shows yet: her postseason is
    /// not discarded, it is a second row. Through the database escape hatch for the reason
    /// <c>MultiSeasonTests</c> uses it — the pages that render this arrive in #215.
    /// </summary>
    [Fact]
    public async Task APlayerWhoPlayedInBoth_HoldsTwoAggregateRows()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);

        await PlayTheFirstPostseasonGameAsync(site);

        // Not ordered in the query: phase is stored as a string, so the database would
        // sort it alphabetically and put the postseason first. Each row is named instead.
        var rows = await site.QueryAsync(async db => await db.SeasonBattingLines.AsNoTracking()
            .Where(l => l.Player!.ProviderId == GianelloniId)
            .Select(l => new { l.Phase, l.Games, l.AtBats, l.Hits })
            .ToListAsync());

        Assert.Equal(2, rows.Count);
        var regular = rows.Single(r => r.Phase == GamePhase.RegularSeason);
        var postseason = rows.Single(r => r.Phase == GamePhase.Postseason);
        Assert.Equal((1, 5, 3), (regular.Games, regular.AtBats, regular.Hits));
        Assert.Equal((1, 4, 1), (postseason.Games, postseason.AtBats, postseason.Hits));
    }

    /// <summary>
    /// The consequence ADR-0012 names and the promise it protects: aggregates recompute on
    /// boxscore ingest and a phase is written at games-index ingest, so a game the date
    /// backstop called regular and a later snapshot calls postseason would leave a total
    /// summed across both phases behind it. Nothing re-reads the box score here — the
    /// second games-index snapshot is the whole of the change, and the total moves anyway.
    /// </summary>
    [Fact]
    public async Task ReclassifyingAGame_RecomputesTheTotalsItFeeds()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);

        // Staged wrong first, the way the classification suite stages it: with the feed's
        // own season end as the boundary, Series A is inside the regular season and her
        // two games are summed into one line — 9 at-bats, 4 hits.
        await site.ExecuteAsync(async db =>
            (await db.Seasons.SingleAsync(s => s.ProviderId == InauguralSeasonId))
            .RegularSeasonEnd = TheFeedsSeasonEndDate);
        await PlayTheFirstPostseasonGameAsync(site);
        Assert.Equal(GamePhase.RegularSeason, await PhaseAsync(site, SeriesAGame1));
        Assert.Equal(["2", "9", "4"], GamesAtBatsHits(await SeasonBattingAsync(site)));

        // The provider sets its flags. One games-index snapshot, no box score.
        await site.IngestGamesIndexAsync(PostseasonFlagged);

        Assert.Equal(GamePhase.Postseason, await PhaseAsync(site, SeriesAGame1));
        Assert.Equal(["1", "5", "3"], GamesAtBatsHits(await SeasonBattingAsync(site)));
    }

    /// <summary>Her season batting table as a reader sees it, cell by cell.</summary>
    private static async Task<IReadOnlyList<string>> SeasonBattingAsync(SiteHarness site) =>
        HtmlAssert.Cells(HtmlAssert.Table(
            await site.GetPageAsync($"/players/{GianelloniId}"), "data-season-batting"));

    /// <summary>G, AB and H out of that table — the columns the postseason game moves.</summary>
    private static IReadOnlyList<string> GamesAtBatsHits(IReadOnlyList<string> cells) =>
        [cells[0], cells[2], cells[4]];

    /// <summary>
    /// Every ranked row of a leaderboard, in the order the page ranks them: who she is,
    /// and every figure printed against her.
    /// </summary>
    /// <remarks>
    /// Her id and not her name, which is not fastidiousness — the postseason box score
    /// spells Ela Day-Bédard with the accent the August one lost, so ingesting it renames
    /// her on every page of the site. That is a box score correcting the spelling of a
    /// woman's name and has nothing to do with phase, and a test that compared labels
    /// would fail on it while proving nothing.
    /// </remarks>
    private static async Task<IReadOnlyList<string>> BoardAsync(SiteHarness site, string path)
    {
        var html = await site.GetPageAsync(path);
        return Regex.Matches(
                html,
                """<tr[^>]*data-leaderboard-player-id="(?<id>[^"]+)".*?</tr>""",
                RegexOptions.Singleline)
            .Select(match => string.Join(
                "|",
                match.Groups["id"].Value,
                // Past the player and her club, which are the two cells the rename moves.
                string.Join("|", HtmlAssert.Cells(match.Value).Skip(2))))
            .ToList();
    }

    /// <summary>
    /// Each tile of the leaders strip as its stat and its figure — <c>avg=1.000</c>. The
    /// woman named on it is deliberately not read: the two rate tiles rank the qualified
    /// set, whose bar this ticket leaves moving (see the class remarks), so a comparison
    /// by name would be asserting #214 and failing until it lands.
    /// </summary>
    private static async Task<IReadOnlyList<string>> LeadersStripAsync(SiteHarness site)
    {
        var html = await site.GetPageAsync("/");
        var strip = Regex.Match(html, """<section[^>]*data-leaders-strip.*?</section>""", RegexOptions.Singleline);
        Assert.True(strip.Success, "The home page rendered no leaders strip");

        var tiles = Regex.Matches(
            strip.Value, """<li[^>]*data-leader="(?<key>[^"]+)".*?</li>""", RegexOptions.Singleline);
        Assert.NotEmpty(tiles);
        return tiles
            .Select(tile =>
            {
                var figure = Regex.Match(tile.Value, "<span[^>]*>(?<figure>[^<]*)</span>");
                Assert.True(figure.Success, $"The {tile.Groups["key"].Value} tile printed no figure");
                return $"{tile.Groups["key"].Value}={WebUtility.HtmlDecode(figure.Groups["figure"].Value).Trim()}";
            })
            .ToList();
    }

    private static Task<GamePhase> PhaseAsync(SiteHarness site, string gameProviderId) =>
        site.QueryAsync(async db => await db.Games
            .Where(g => g.ProviderId == gameProviderId)
            .Select(g => g.Phase)
            .SingleAsync());
}
