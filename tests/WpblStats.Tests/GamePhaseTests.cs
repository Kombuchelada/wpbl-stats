using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// Which phase a game belongs to (ADR-0012, issue #212) — the site's own reading of two
/// providers, decided in priority order: the provider's flags when it sets any, and the
/// scheduled start against the stored end of the regular season when it does not.
/// </summary>
/// <remarks>
/// Nothing renders a phase yet — no total, page or leaderboard reads it until #213 — so
/// these go through the harness's database escape hatch, as <c>MultiSeasonTests</c> and
/// <c>RegularSeasonBoundaryTests</c> do for the other things no page shows. The seam is
/// still the site: fixtures in, and the rows a later ingest run would find.
/// <para>
/// Both fixtures carry <c>counts_in_standings: true</c> on every postseason entry, which
/// is deliberate. It is what the feed has sent on all fifty-nine of its games, and it is
/// what makes these tests hostile: a fixture that turned the flag off would keep the
/// postseason out of every total through <see cref="Game.CountsTowardSeasonTotals"/>
/// rather than through its phase, and would pass whatever this classified.
/// </para>
/// </remarks>
[Collection(PostgresCollection.Name)]
public sealed class GamePhaseTests(PostgresFixture postgres)
{
    /// <summary>
    /// Series A as the feed would serve it if it ever set the flags: the 1/4 seeds,
    /// 2026-09-09 to 2026-09-13, San Francisco hosting games one and three. The three
    /// entries carry the signals separately as well as together — game one has the whole
    /// set, game two only <c>eventType.isPostSeason</c>, game three only a
    /// <c>game_type</c> other than <c>regular</c> — because the feed has never sent either
    /// and there is no reason to think it would start sending both at once.
    /// </summary>
    private const string PostseasonFlagged = "games-index-postseason-flagged.json";

    /// <summary>
    /// The same four games as the feed actually serves them: <c>game_type: "regular"</c>,
    /// <c>eventTypeCode: "regular"</c> and <c>isPostSeason: false</c> on every one,
    /// postseason included. This is the case with no captured example, and the one the
    /// ninth of September is most likely to hand us.
    /// </summary>
    private const string PostseasonUnflagged = "games-index-postseason-unflagged.json";

    /// <summary>
    /// San Francisco 14, Boston 6 — the game of 2026-08-28 transplanted onto Series A
    /// Game 1, the way <c>boxscore-second-season.json</c> transplants a real game into a
    /// season nobody has played. A postseason game has to produce real lines, or a phase
    /// is a column on a row nothing hangs off.
    /// </summary>
    private const string SeriesAGame1Boxscore = "boxscore-postseason.json";

    /// <summary>Series A, games one to three. The first is final; the others are not.</summary>
    private const string SeriesAGame1 = "x2026postseason1";

    private const string SeriesAGame2 = "x2026postseason2";
    private const string SeriesAGame3 = "x2026postseason3";

    /// <summary>
    /// The last regular-season game of the inaugural season, 2026-09-06 — the boundary
    /// itself, and so the game a classifier off by a day gets wrong first.
    /// </summary>
    private const string LastRegularSeasonGame = "yw5gv1ay5saolsy6";

    private const string FirebellsId = "vhubhz8li07tmgq8";
    private const string HuntersId = "9f08or2mffx81409";

    private const string InauguralSeasonId = "c9sgab9f9yx00z75";

    /// <summary>
    /// What the Presto feed calls the season's end (api-recon § "Season id"): 2026-11-15,
    /// the outer bound of the whole competition and two months past the Championship.
    /// Staged as the boundary where a test needs a date that puts the postseason inside
    /// the regular season — the exact wrong answer ADR-0012 rejected.
    /// </summary>
    private static readonly DateOnly TheFeedsSeasonEndDate = new(2026, 11, 15);

    [Fact]
    public async Task WhenTheProviderSaysSo_TheGameIsPostseason()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        await site.IngestGamesIndexAsync(PostseasonFlagged);

        // All three, because the fixture splits the signals one per game: the boolean and
        // the game type each have to be read for this to pass.
        Assert.Equal(GamePhase.Postseason, await PhaseAsync(site, SeriesAGame1));
        Assert.Equal(GamePhase.Postseason, await PhaseAsync(site, SeriesAGame2));
        Assert.Equal(GamePhase.Postseason, await PhaseAsync(site, SeriesAGame3));
    }

    /// <summary>
    /// The backstop, and the centre of gravity of the whole decision: the same three games
    /// with every flag the feed sends reading exactly as it reads on a game in July.
    /// Nothing but the scheduled start says these are postseason, and nothing else is
    /// going to.
    /// </summary>
    [Fact]
    public async Task WhenTheProviderSaysNothing_TheScheduledStartSaysIt()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        await site.IngestGamesIndexAsync(PostseasonUnflagged);

        Assert.Equal(GamePhase.Postseason, await PhaseAsync(site, SeriesAGame1));
        Assert.Equal(GamePhase.Postseason, await PhaseAsync(site, SeriesAGame2));
        Assert.Equal(GamePhase.Postseason, await PhaseAsync(site, SeriesAGame3));
    }

    /// <summary>
    /// And the order between them, in one test because the order is only visible where the
    /// two disagree. The boundary is staged as the feed's own season end date, which puts
    /// all three games inside the regular season — so the first assertion is the date
    /// getting it wrong, on purpose, and the second is the flag overriding it. A test that
    /// only ingested the flagged fixture would pass on a classifier that read the date and
    /// ignored the flags entirely.
    /// </summary>
    [Fact]
    public async Task AProviderFlag_OverridesTheDate()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(PostseasonUnflagged);
        await site.ExecuteAsync(async db =>
            (await db.Seasons.SingleAsync(s => s.ProviderId == InauguralSeasonId))
            .RegularSeasonEnd = TheFeedsSeasonEndDate);

        await site.IngestGamesIndexAsync(PostseasonUnflagged);

        Assert.Equal(GamePhase.RegularSeason, await PhaseAsync(site, SeriesAGame1));
        Assert.Equal(GamePhase.RegularSeason, await PhaseAsync(site, SeriesAGame2));
        Assert.Equal(GamePhase.RegularSeason, await PhaseAsync(site, SeriesAGame3));

        // The same games, the same wrong boundary, and the flags set.
        await site.IngestGamesIndexAsync(PostseasonFlagged);

        Assert.Equal(GamePhase.Postseason, await PhaseAsync(site, SeriesAGame1));
        Assert.Equal(GamePhase.Postseason, await PhaseAsync(site, SeriesAGame2));
        Assert.Equal(GamePhase.Postseason, await PhaseAsync(site, SeriesAGame3));
    }

    /// <summary>
    /// The other end of the same rule: a date past the boundary is the only thing that
    /// makes a game postseason, so a game on the boundary itself is not one. This is the
    /// game a classifier that compared the wrong way round, or in the wrong time zone,
    /// gets wrong — 2026-09-06, first pitch half past six in the evening in Springfield,
    /// which is half past eleven at night in UTC.
    /// </summary>
    [Fact]
    public async Task AGameOnTheBoundaryItself_StaysRegularSeason()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        await site.IngestGamesIndexAsync(PostseasonUnflagged);

        Assert.Equal(GamePhase.RegularSeason, await PhaseAsync(site, LastRegularSeasonGame));
    }

    /// <summary>
    /// Round is created and left empty by this work: it is where <c>playoffs</c> and
    /// <c>championship</c> go when a bracket is built, and folding them into Phase would
    /// leave every future aggregate to remember to sum two of them together.
    /// </summary>
    [Fact]
    public async Task Round_IsCreatedEmpty()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        await site.IngestGamesIndexAsync(PostseasonFlagged);

        Assert.Empty(await site.QueryAsync(async db => await db.Games
            .Where(g => g.Round != null)
            .Select(g => g.ProviderId)
            .ToListAsync()));
    }

    /// <summary>
    /// And a postseason game is a game: it ingests, it reconciles and it renders exactly
    /// as a regular-season one does, because phase decides which bucket a number is summed
    /// into and nothing about where the number came from.
    /// </summary>
    [Fact]
    public async Task APostseasonGame_RendersAsAnyOtherGameDoes()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(PostseasonUnflagged);

        await site.IngestBoxscoreAsync(SeriesAGame1Boxscore);

        var html = await site.GetPageAsync($"/games/{SeriesAGame1}");
        Assert.Equal(
            ["Boston Hunters", "0", "0", "0", "3", "0", "1", "2", "6", "9", "4"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-linescore-team-id", HuntersId)));
        Assert.Contains(
            "14", HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-linescore-team-id", FirebellsId)));
        Assert.Equal(GamePhase.Postseason, await PhaseAsync(site, SeriesAGame1));
    }

    private static Task<GamePhase> PhaseAsync(SiteHarness site, string gameProviderId) =>
        site.QueryAsync(async db => await db.Games
            .Where(g => g.ProviderId == gameProviderId)
            .Select(g => g.Phase)
            .SingleAsync());
}
