using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;
using WpblStats.Data;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// No published total spans two phases, and a reader is shown both (ADR-0012, issues
/// #213, #214 and #215). Phase is in the aggregate key, so a player holds one row per
/// phase she played in, every read of a season total names the phase it is a total of, and
/// the qualification bar those totals are ranked under counts regular-season games only.
/// </summary>
/// <remarks>
/// What this suite is really pinning is an absence: on the ninth of September the first
/// postseason game goes final and <em>nothing a reader can currently see moves</em>. That
/// is a hard thing to test, because the default behaviour it is guarding against produces
/// no error and no disagreement — just a slightly larger number on a cached page. So every
/// test here takes the same shape: read the page, ingest the postseason game, read the
/// page again, and assert the two readings are the same string.
/// <para>
/// The tests from <c>APlayerWhoPlayedInBoth_ShowsHerPostseasonBelowHerSeason</c> down are
/// #215's and are the opposite shape, because they are about a presence rather than an
/// absence: her September is on the page under its own headings, the club's is under
/// theirs, each Total sums its own section, and a woman whose club was not in Series A has
/// no Postseason heading at all — which is an acceptance criterion in both directions,
/// since an empty table under one says she was there and did nothing.
/// </para>
/// <para>
/// The qualification bar was the one thing #213 could not hold still, and #214 freezes
/// it: the per-team completed-game count it pro-rates against counts regular-season games
/// only, so Series A Game 1 going final no longer doubles the bar for San Francisco and
/// Boston. The <c>players=all</c> that stood in for it here is gone — the boards are read
/// qualified, which is what a reader gets and a stronger claim than the unfiltered
/// reading was. The leaders strip is still compared by figure and not by name, for the
/// reason given where it is read: a box score restoring the accent to Ela Day-Bédard's
/// name is not a phase bug, and it is not this suite's to fail on.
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

    /// <summary>The two Series A fixtures still to be played — the 11th and the 13th.</summary>
    private const string SeriesAGame2 = "x2026postseason2";

    private const string SeriesAGame3 = "x2026postseason3";

    /// <summary>
    /// The last regular-season game of the inaugural season, 2026-09-06: San Francisco
    /// hosting Boston, and the row the divider falls under.
    /// </summary>
    private const string LastRegularSeasonGame = "yw5gv1ay5saolsy6";

    /// <summary>
    /// The league's own table, captured 2026-08-09 — the one <c>StandingsTests</c> runs
    /// on. Nothing here re-reads its rows; what these tests are about is what the page
    /// says the table <em>is</em>.
    /// </summary>
    private const string StandingsSnapshot = "standings-c9sgab9f9yx00z75-20260809T021434Z.json";

    /// <summary>
    /// The same game with Gianelloni's official hits tampered 1 → 2 — Series A Game 1 as
    /// <c>boxscore-corrupted-gianelloni-hits.json</c> is the August final. One line
    /// disagrees and it is hers, so hers publishes the league's figures and the page
    /// discloses one game (ADR-0011).
    /// </summary>
    private const string PostseasonTamperedBoxscore = "boxscore-postseason-corrupted-hits.json";

    /// <summary>The August final every other suite runs on, and Series A's two clubs.</summary>
    private const string SfBosGameId = "qk2oug9ikob2a1hl";

    private const string SfTeamId = "vhubhz8li07tmgq8";

    /// <summary>
    /// Los Angeles, who play no September game in these fixtures — the club whose page
    /// has to be missing a section rather than showing an empty one.
    /// </summary>
    private const string LosAngelesTeamId = "v4gisr4rbgmn67b0";

    /// <summary>
    /// She bats in both: 5 AB and 3 H on the third of August, 4 AB and 1 H in Series A
    /// Game 1. So her regular-season line is wrong the moment the two are summed together,
    /// and she is the player who has two aggregate rows to hold.
    /// </summary>
    private const string GianelloniId = "v3d0akr1chosb9hc";

    /// <summary>
    /// One inning of relief on the second of August, which is exactly the bar at one team
    /// game and half of it at two: she is the player the qualification denominator drops
    /// the moment a postseason game is counted into it, and so the margin #214 froze.
    /// </summary>
    private const string SchianoId = "kodbwa3vuzo1kbzt";

    /// <summary>
    /// Kelsie Whitmore, who started for San Francisco in both parts of the year: three
    /// innings on the second of August and five in Series A Game 1.
    /// </summary>
    private const string WhitmoreId = "5htcb87cbshse09e";

    /// <summary>
    /// Peyton Coria, who appears in Series A Game 1 and in no game before it — the page
    /// that is a postseason section with nothing above it.
    /// </summary>
    private const string CoriaId = "vjeeaoxap16nadnw";

    /// <summary>
    /// Mo'ne Davis of Los Angeles, whose club is not in Series A: a woman with a season
    /// and no postseason, which is most of the league.
    /// </summary>
    private const string MoneDavisId = "621he4harla4rfs1";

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

    /// <summary>
    /// The boards as a reader arrives at them — qualified, which since #214 is a stronger
    /// claim than the same reading with <c>players=all</c>. It asserts both halves at
    /// once: no postseason figure ranks, and the bar deciding who is ranked at all did not
    /// move when the postseason game went final.
    /// </summary>
    [Fact]
    public async Task APostseasonGame_DoesNotMoveEitherLeaderboard()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);
        var batting = await BoardAsync(site, "/leaders/batting?sort=avg&dir=desc");
        var pitching = await BoardAsync(site, "/leaders/pitching?sort=era&dir=asc");

        await PlayTheFirstPostseasonGameAsync(site);

        Assert.Equal(batting, await BoardAsync(site, "/leaders/batting?sort=avg&dir=desc"));
        Assert.Equal(pitching, await BoardAsync(site, "/leaders/pitching?sort=era&dir=asc"));
    }

    /// <summary>
    /// The bar stops rising on the sixth of September (ADR-0012, issue #214), and this is
    /// the player it stops rising over. Gigi Schiano threw one inning of relief on the
    /// second of August: at one team game that is exactly the bar and at two it is half of
    /// it, so a Series A game counted into her club's denominator takes her off the board
    /// in October without her throwing a pitch.
    /// </summary>
    /// <remarks>
    /// Named rather than left to the whole-board comparison above, which would catch it
    /// but would report it as a diff. The equality test says the boards did not move; this
    /// one says which woman it is that a rising bar would have removed, so a future change
    /// that quietly re-broadens the denominator fails with her name in the message.
    /// </remarks>
    [Fact]
    public async Task APostseasonGame_DoesNotRaiseTheQualificationBar()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);
        Assert.Contains(SchianoId, await site.GetPageAsync("/leaders/pitching"));

        await PlayTheFirstPostseasonGameAsync(site);

        Assert.Contains(SchianoId, await site.GetPageAsync("/leaders/pitching"));
    }

    /// <summary>
    /// The other thing a phase-blind denominator does, and the one no single player shows:
    /// it makes the bar a function of how long your club survived. San Francisco and
    /// Boston are playing Series A and Los Angeles and New York are done for the year, and
    /// a board that asked more of the two still playing would be rewarding survival with a
    /// higher bar rather than measuring a summer.
    /// </summary>
    /// <remarks>
    /// Through the database escape hatch, as <c>SupersededEntryTests</c> reads the same
    /// count for the same reason: the denominator is arithmetic behind a board and no page
    /// prints it, so the alternative is inferring four numbers from who is missing from
    /// two tables.
    /// </remarks>
    [Fact]
    public async Task AClubStillPlaying_FacesTheBarOfOneAlreadyEliminated()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);

        await PlayTheFirstPostseasonGameAsync(site);

        // One final regular-season game apiece in the August snapshot, and Series A Game 1
        // is not a fourth club's — it is San Francisco's and Boston's, and it counts for
        // neither.
        var completed = await site.QueryAsync(db => TeamGames.CountAsync(db, GamePhase.RegularSeason));
        Assert.Equal(4, completed.Count);
        Assert.Equal([1], completed.Values.Distinct());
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
    /// The other half of the same claim, one layer below the page that now shows it: her
    /// postseason is not discarded, it is a second row. Through the database escape hatch
    /// for the reason <c>MultiSeasonTests</c> uses it — the tables below assert what a
    /// reader sees, and this asserts the shape a later ingest run would find.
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

    // ————————————————————————————————————————————————————————————————————————————————
    // #215: what a reader actually sees. Everything above says a season total did not
    // move; everything below says her postseason is on the page beside it.
    // ————————————————————————————————————————————————————————————————————————————————

    /// <summary>
    /// The ticket the reader sees (#215), and the reason the epic exists: her September
    /// beside her summer rather than inside it. Her season table has not moved a column —
    /// that is the suite's other half — and the postseason table under it is Series A Game
    /// 1 and nothing else.
    /// </summary>
    [Fact]
    public async Task APlayerWhoPlayedInBoth_ShowsHerPostseasonBelowHerSeason()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);
        var season = await SeasonBattingAsync(site);

        await PlayTheFirstPostseasonGameAsync(site);

        var html = await site.GetPageAsync($"/players/{GianelloniId}");
        Assert.Equal(season, HtmlAssert.Cells(HtmlAssert.Table(html, "data-season-batting")));

        // G PA AB R H 2B 3B HR RBI BB SO SB CS AVG OBP SLG OPS — one for four with a walk,
        // a run and a run batted in, which is her Series A line and no part of her August.
        Assert.Equal(
            ["1", "5", "4", "1", "1", "0", "0", "0", "1", "1", "1", "0", "0", ".250", ".400", ".250", ".650"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-postseason-batting")));

        // Three assists at second and nothing else touched: fielding follows the same rule
        // as the two families, which is the whole of user story 3.
        Assert.Equal(
            ["2B", "1", "3", "0", "3", "0", "0", "1.000", "0", "0", "0"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-postseason-fielding")));

        Assert.Contains("Postseason batting", html);
        Assert.Contains("Postseason fielding", html);
    }

    /// <summary>
    /// The other family, on the woman who is both: Whitmore started Series A Game 1 and
    /// went five, having gone three in August. Two pitching tables, neither summing the
    /// other.
    /// </summary>
    [Fact]
    public async Task ATwoWayPlayer_SplitsHerPitchingTheSameWay()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);

        await PlayTheFirstPostseasonGameAsync(site);

        var html = await site.GetPageAsync($"/players/{WhitmoreId}");

        // G IP H R ER BB SO ERA WHIP, August then September.
        Assert.Equal(
            ["1", "3.0", "1", "1", "0", "2", "1", "0.00", "1.00"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-season-pitching")));
        Assert.Equal(
            ["1", "5.0", "7", "3", "3", "1", "6", "5.40", "1.60"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-postseason-pitching")));
    }

    /// <summary>
    /// The absent case, and it is an acceptance criterion in its own right: an empty table
    /// under a Postseason heading says a woman was there and did nothing, which for most
    /// of a league whose semi-finals two clubs sat out is a plain untruth. Mo'ne Davis
    /// plays for Los Angeles, who are not in Series A.
    /// </summary>
    [Fact]
    public async Task APlayerWithNoPostseason_ShowsNoPostseasonSectionAtAll()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);

        await PlayTheFirstPostseasonGameAsync(site);

        var html = await site.GetPageAsync($"/players/{MoneDavisId}");

        // She has a page with tables on it — the absence below is a section missing and
        // not a page that failed to load.
        Assert.Contains("data-season-batting", html);
        Assert.DoesNotContain("data-postseason", html);
        Assert.DoesNotContain("Postseason", html);
    }

    /// <summary>
    /// The player the split is only visible for at all: Peyton Coria pitched in Series A
    /// Game 1 and in no game before it. Her page is a postseason section with no season
    /// section above it — not the "no stats yet" sentence, which would be the page calling
    /// two innings nothing.
    /// </summary>
    [Fact]
    public async Task APlayerWhoOnlyPlayedInThePostseason_IsShownIt()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);

        await PlayTheFirstPostseasonGameAsync(site);

        var html = await site.GetPageAsync($"/players/{CoriaId}");

        Assert.DoesNotContain("data-player-no-stats", html);
        Assert.DoesNotContain("data-season-pitching", html);
        Assert.Equal(
            ["1", "2.0", "2", "3", "1", "2", "3", "4.50", "2.00"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-postseason-pitching")));

        // And her club is named, from the only line she has — the same answer /players
        // gives for the same reason: a blank club is a worse one than a September one.
        Assert.Contains("San Francisco Firebells", html);
    }

    /// <summary>
    /// Where a game log lands. A log sits under the total it adds up to, so a September
    /// row under an August total reads as an arithmetic error rather than as a game from
    /// another part of the year — which is why each section carries its own, and why the
    /// postseason rows carry their own hook rather than the season log's.
    /// </summary>
    [Fact]
    public async Task GameLogs_FallUnderTheHeadingTheirTotalIsIn()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);

        await PlayTheFirstPostseasonGameAsync(site);

        var html = await site.GetPageAsync($"/players/{GianelloniId}");

        var seasonLog = HtmlAssert.Table(html, "data-batting-log");
        Assert.Contains(SfBosGameId, seasonLog);
        Assert.DoesNotContain(SeriesAGame1, seasonLog);

        var postseasonLog = HtmlAssert.Table(html, "data-postseason-batting-log");
        Assert.Contains($"data-postseason-log-game-id=\"{SeriesAGame1}\"", postseasonLog);
        Assert.DoesNotContain(SfBosGameId, postseasonLog);

        // Fielding keeps its own row hook in both sections, for the reason it has one at
        // all: a fielder can have a row there and none in either family's log.
        Assert.Contains(
            $"data-postseason-fielding-log-game-id=\"{SeriesAGame1}\"",
            HtmlAssert.Table(html, "data-postseason-fielding-log"));
    }

    /// <summary>
    /// The club's half of the same rule: two Total rows, each summing its own section.
    /// San Francisco's August total does not move when they play in September, and the
    /// section below it is Series A Game 1 — twenty-eight at bats, eleven hits, seven
    /// innings pitched.
    /// </summary>
    [Fact]
    public async Task TeamPage_SplitsBattingAndPitchingByPhase()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);
        var before = await site.GetPageAsync($"/teams/{SfTeamId}");
        var seasonBatting = HtmlAssert.Cells(HtmlAssert.TableRow(before, "data-team-batting-total"));
        var seasonPitching = HtmlAssert.Cells(HtmlAssert.TableRow(before, "data-team-pitching-total"));

        await PlayTheFirstPostseasonGameAsync(site);

        var html = await site.GetPageAsync($"/teams/{SfTeamId}");
        Assert.Equal(seasonBatting, HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-team-batting-total")));
        Assert.Equal(seasonPitching, HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-team-pitching-total")));

        // PA AB R H 2B 3B HR RBI BB SO SB then AVG OBP SLG OPS. Thirty-nine plate
        // appearances against the box score's own 28 AB + 7 BB + 1 HBP + 2 SF, because a
        // Firebell reached on Boston's catcher's interference and that is a trip to the
        // plate the official columns have nowhere to put.
        Assert.Equal(
            ["Total", "39", "28", "14", "11", "2", "0", "1", "13", "7", "7", "1", ".393", ".500", ".571", "1.071"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-team-postseason-batting-total")));

        // IP H R ER BB SO ERA WHIP.
        Assert.Equal(
            ["Total", "7.0", "9", "6", "4", "3", "9", "5.14", "1.71"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-team-postseason-pitching-total")));

        // And the rows under each heading add up to the Total printed with them, which is
        // the claim "sums its own section" actually makes.
        AssertColumnsSumToTotal(
            html, "data-team-postseason-batting", "data-team-postseason-batting-total", through: 11);
        AssertColumnsSumToTotal(
            html, "data-team-postseason-pitching", "data-team-postseason-pitching-total",
            through: 6, from: 2);
    }

    /// <summary>
    /// The club that is not playing in September. Los Angeles were eliminated by the
    /// table before Series A began, and their page says so by having nothing to say.
    /// </summary>
    [Fact]
    public async Task ATeamWithNoPostseason_ShowsNoPostseasonSectionAtAll()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);

        await PlayTheFirstPostseasonGameAsync(site);

        var html = await site.GetPageAsync($"/teams/{LosAngelesTeamId}");

        Assert.Contains("data-team-batting-total", html);
        Assert.DoesNotContain("data-team-postseason", html);
        Assert.DoesNotContain("Postseason", html);
    }

    /// <summary>
    /// A postseason line is derived, proved and published by exactly the machinery a
    /// regular-season one is (ADR-0012), so the page-level disclosure has to count a
    /// September game like any other. It could not before #215: the notice named the
    /// regular season, because until now that was the only phase the page rendered.
    /// </summary>
    /// <remarks>
    /// Series A Game 1 with Gianelloni's official hits tampered 1 → 2, which is the
    /// regular-season fixture <c>boxscore-corrupted-gianelloni-hits.json</c> in September:
    /// one line disagrees, it is hers, and it publishes the league's figure rather than
    /// nothing. The clean postseason box score proves through, so an arranged
    /// disagreement is the only way to see the notice in a phase at all.
    /// </remarks>
    [Fact]
    public async Task ALeaguesFigureInThePostseason_IsDisclosedLikeAnyOther()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);
        await site.IngestGamesIndexAsync(PostseasonUnflagged);
        await site.IngestBoxscoreAsync(PostseasonTamperedBoxscore);

        var html = await site.GetPageAsync($"/players/{GianelloniId}");

        // One game, and it is the September one: her two August finals proved.
        Assert.Contains("data-league-figures=\"1\"", html);
        Assert.Contains(SeriesAGame1, html);

        // And the figure published under the postseason heading is the league's: two hits
        // where the play-by-play could only prove one.
        Assert.Equal("2", HtmlAssert.Cells(HtmlAssert.Table(html, "data-postseason-batting"))[4]);
    }

    // ————————————————————————————————————————————————————————————————————————————————
    // #216: the front page, once the season it describes is over. The standings stop
    // moving and say so, and the games that come next are in the schedule where they
    // belong rather than in a second place a reader has to find.
    // ————————————————————————————————————————————————————————————————————————————————

    /// <summary>
    /// The standings are the league's own table, taken and never rebuilt (CONTEXT.md,
    /// <b>Standings</b>), and the league publishes no postseason one — the endpoint refuses
    /// <c>scope=postseason</c> outright. So the table simply stops, and left unlabelled a
    /// stopped table reads as a live one.
    /// </summary>
    [Fact]
    public async Task OnceEveryRegularSeasonGameIsSettled_TheStandingsSayTheyAreFinal()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);
        await site.IngestStandingsAsync(StandingsSnapshot);
        await PlayTheFirstPostseasonGameAsync(site);

        await PlayOutTheRegularSeasonAsync(site);

        var html = await site.GetHomePageAsync();
        Assert.Contains("Final regular-season standings", html);

        // The table itself is untouched — this is a label on the league's rows and not a
        // second reading of them.
        Assert.Contains("data-standings-team-id", html);
    }

    /// <summary>
    /// And the other direction, which is an acceptance criterion of its own: while there
    /// is a regular-season game left to play the table can still move, so calling it final
    /// would be a plain untruth on every day of the summer.
    /// </summary>
    [Fact]
    public async Task WhileTheRegularSeasonIsStillBeingPlayed_TheStandingsAreNotCalledFinal()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);
        await site.IngestStandingsAsync(StandingsSnapshot);

        // The first postseason game is already final here, which is the hostile part: a
        // page that decided this from "has anybody played in September" rather than from
        // the regular season's own games would freeze the table with twenty-eight of them
        // unplayed.
        await PlayTheFirstPostseasonGameAsync(site);

        var html = await site.GetHomePageAsync();
        Assert.Contains("data-standings-team-id", html);
        Assert.DoesNotContain("Final regular-season standings", html);
    }

    /// <summary>
    /// A season nobody has read the boundary for is not a season this site knows the
    /// regular season of, so it does not get the label — even with every game it holds
    /// played out. The boundary is null on a season whose league records have not been
    /// read and whom the curation does not name (<c>Season.RegularSeasonEnd</c>, #211), and
    /// on a static archive it stays that way; the label is a claim about a part of the year
    /// ending, and that claim needs the date it ended on to be a fact somewhere.
    /// </summary>
    [Fact]
    public async Task WithNoRecordedBoundary_TheStandingsAreNotCalledFinalEither()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);
        await site.IngestStandingsAsync(StandingsSnapshot);
        await PlayTheFirstPostseasonGameAsync(site);

        // Every game settled *and* the boundary erased, in that order and in one write, so
        // that the only thing left to refuse the label is the missing boundary. A later
        // games-index snapshot would write the curated judgement back.
        await PlayOutTheRegularSeasonAsync(site, forgetTheBoundary: true);

        Assert.DoesNotContain("Final regular-season standings", await site.GetHomePageAsync());
    }

    /// <summary>
    /// Where a postseason game goes: in the same schedule, in date order, behind a divider
    /// marking where the regular season ended (ADR-0012). Not in a section of its own —
    /// these are the next games played, and splitting them makes a reader hunt for
    /// tonight's game.
    /// </summary>
    [Fact]
    public async Task ThePostseason_IsInTheHomeScheduleInDateOrderBehindADivider()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);

        await PlayTheFirstPostseasonGameAsync(site);

        var html = await site.GetHomePageAsync();

        // The last regular-season game, the break, and then Series A in the order it is
        // played — 9th, 11th, 13th.
        Assert.Equal(
            [
                LastRegularSeasonGame, "divider:Postseason",
                SeriesAGame1, SeriesAGame2, SeriesAGame3,
            ],
            ScheduleRows(html, "game-id").TakeLast(5));

        // One break in a schedule with one boundary in it: a divider per postseason game
        // would be a section heading over every row.
        Assert.Single(Regex.Matches(html, "data-phase-divider="));

        // And no bracket, no series record, no seed (ADR-0012, "The bracket is deferred,
        // not designed"): a postseason game renders as a game and the reader counts.
        Assert.DoesNotContain("Series", html);
    }

    /// <summary>A club's own schedule divides in exactly the same place.</summary>
    [Fact]
    public async Task ATeamSchedule_DividesWhereTheHomeScheduleDoes()
    {
        await using var site = await StartWithTheRegularSeasonAsync(postgres);

        await PlayTheFirstPostseasonGameAsync(site);

        // San Francisco, who played the last regular-season game and all three of Series A.
        var schedule = HtmlAssert.Table(
            await site.GetPageAsync($"/teams/{SfTeamId}"), "data-team-schedule");

        Assert.Equal(
            [
                LastRegularSeasonGame, "divider:Postseason",
                SeriesAGame1, SeriesAGame2, SeriesAGame3,
            ],
            ScheduleRows(schedule, "schedule-game-id").TakeLast(5));
    }

    /// <summary>
    /// The rest of the regular season played out: every game of it final, which is what
    /// makes the standings' last reading their final one. Staged rather than ingested
    /// because no captured snapshot has it — the archive's latest games index is the
    /// fourth of September, with the last three fixtures still to come.
    /// </summary>
    /// <param name="forgetTheBoundary">
    /// Also clears the season's recorded end of the regular season, for the one test about
    /// a season nobody has read it for.
    /// </param>
    private static Task PlayOutTheRegularSeasonAsync(
        SiteHarness site, bool forgetTheBoundary = false) =>
        site.ExecuteAsync(async db =>
        {
            foreach (var game in await db.Games.Where(g => g.Phase == GamePhase.RegularSeason).ToListAsync())
                game.Status = "Final";

            if (forgetTheBoundary)
                (await db.Seasons.SingleAsync(s => s.ProviderId == InauguralSeasonId))
                    .RegularSeasonEnd = null;
        });

    /// <summary>
    /// A schedule as a reader reads down it: each row's game id in document order, with
    /// the phase divider named where it falls — <c>divider:Postseason</c>. Both markers
    /// in one pass, because what this suite is asserting is not that the rows are there
    /// but where the break between them is.
    /// </summary>
    private static IReadOnlyList<string> ScheduleRows(string html, string idAttribute) =>
        Regex.Matches(html, $"""data-(phase-divider|{idAttribute})="([^"]+)""")
            .Select(match => match.Groups[1].Value == "phase-divider"
                ? $"divider:{match.Groups[2].Value}"
                : match.Groups[2].Value)
            .ToList();

    /// <summary>
    /// Asserts the player rows above a team Total row sum to it, over the counting columns
    /// only — <paramref name="from"/> to <paramref name="through"/> inclusive, indexed from
    /// the row header at 0. <c>TeamPageTests</c> asserts the same property of the season
    /// tables; this one is scoped to the table the total is in, which is what makes it a
    /// test of the section rather than of the page.
    /// </summary>
    private static void AssertColumnsSumToTotal(
        string html, string table, string totalRow, int through, int from = 1)
    {
        var section = HtmlAssert.Table(html, table);
        var total = HtmlAssert.Cells(HtmlAssert.TableRow(section, totalRow));
        var players = Regex
            .Matches(section, """<tr[^>]*-player-id=".*?</tr>""", RegexOptions.Singleline)
            .Select(match => HtmlAssert.Cells(match.Value))
            .ToList();
        Assert.NotEmpty(players);

        for (var column = from; column <= through; column++)
            Assert.Equal(total[column], players.Sum(cells => int.Parse(cells[column])).ToString());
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
    /// woman named on it is deliberately not read, and since #214 froze the bar there is
    /// one reason left rather than two: the postseason box score spells Ela Day-Bédard
    /// with the accent the August one lost, so ingesting it renames her wherever she is
    /// printed. That is a box score correcting a woman's name and nothing to do with
    /// phase, and it is the same reason <see cref="BoardAsync"/> keys on her id.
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
