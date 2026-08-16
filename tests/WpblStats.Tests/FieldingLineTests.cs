using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Presto;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// Fielding, which the site takes from the official box score rather than deriving from
/// the play-by-play (issue #127, CONTEXT.md "Fielding line"). That is the whole of what
/// makes it different from the other two families, and every test here is about a
/// consequence of it: nothing reconciles it, no quarantine holds it back, and the
/// finality gate the derived aggregates got for free has to be asked for.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class FieldingLineTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosFinal = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    // The same game two and a half hours earlier, in the top of the third — index and box
    // score both, because a game's status is the index's to say and reading one without
    // the other would be a state the provider never served.
    private const string InProgressGamesSnapshot = "games-index-20260803T004813Z.json";
    private const string SfBosInProgress = "boxscore-qk2oug9ikob2a1hl-20260803T004813Z.json";

    // The final with Gianelloni's official hits tampered 3 → 4, so her *derived* batting
    // cannot be proved and her line is withheld. Her fielding is untouched by that.
    private const string CorruptedBoxscore = "boxscore-corrupted-gianelloni-hits.json";

    private const string GianelloniId = "v3d0akr1chosb9hc";
    private const string WhitmoreId = "5htcb87cbshse09e";
    private const string LeblancId = "19hks0fi4jxlzunj";

    [Fact]
    public async Task Parse_ReadsTheFieldingSubObject()
    {
        var payload = BoxscorePayload.Parse(await ReadFixtureAsync(SfBosFinal));
        var players = payload.AwayTeam!.Players;

        // Four assists at second and nothing else — the provider sends po/a/e even at zero.
        var gianelloni = players.Single(p => p.PlayerId == GianelloniId).Fielding;
        Assert.NotNull(gianelloni);
        Assert.Equal(0, gianelloni.Putouts);
        Assert.Equal(4, gianelloni.Assists);
        Assert.Equal(0, gianelloni.Errors);

        // The four sparse keys are omitted rather than zeroed, and read as zero here —
        // except sba, which she is charged with because she was on the mound for a steal.
        var whitmore = players.Single(p => p.PlayerId == WhitmoreId).Fielding;
        Assert.NotNull(whitmore);
        Assert.Equal(1, whitmore.StolenBasesAllowed);
        Assert.Equal(0, whitmore.DoublePlays);
        Assert.Equal(0, whitmore.CaughtStealingBy);
        Assert.Equal(0, whitmore.PassedBalls);

        // ci is declared on every team's totals and has never appeared on a player.
        Assert.All(players, p => Assert.Equal(0, p.Fielding?.CatcherInterference ?? 0));

        // Every carded player has a block, a designated hitter included — the entries
        // without one are the id-less bench names, which never reach this list at all
        // (api-recon caveat 37).
        Assert.All(payload.HomeTeam!.Players, p => Assert.NotNull(p.Fielding));
        Assert.All(players, p => Assert.NotNull(p.Fielding));
    }

    [Fact]
    public async Task Ingest_StoresTheOfficialFieldingLineAndItsPosition()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var line = await site.QueryAsync(db => db.FieldingLines
            .Include(l => l.Player)
            .SingleAsync(l => l.Player!.ProviderId == LeblancId));

        Assert.Equal("1b", line.Position);
        Assert.Equal(8, line.Putouts);
        Assert.Equal(0, line.Assists);
        Assert.Equal(0, line.Errors);
        Assert.Equal(8, line.TotalChances);
        Assert.Equal(1.0, line.FieldingPercentage);
    }

    /// <summary>
    /// A player with no chance at all fields no percentage. The alternative — 0/0 read as
    /// a perfect 1.000 — would put a designated hitter who took one inning at first above
    /// every shortstop in the league.
    /// </summary>
    [Fact]
    public async Task NoChances_HasNoFieldingPercentageRatherThanAPerfectOne()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var line = await site.QueryAsync(db => db.FieldingLines
            .Include(l => l.Player)
            .SingleAsync(l => l.Player!.ProviderId == WhitmoreId));

        Assert.Equal(0, line.TotalChances);
        Assert.Null(line.FieldingPercentage);
    }

    /// <summary>
    /// The provider charges a double play to every fielder who touched the ball, and a
    /// stolen base to the catcher and the pitcher alike (api-recon caveat 38). So these
    /// columns do not sum across a team's players, and anything that ever adds them up
    /// team-wide will be wrong: this final has exactly one double play, and three players
    /// carrying one each.
    /// </summary>
    [Fact]
    public async Task ParticipationStats_AreChargedToEveryPlayerInvolved()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var doublePlays = await site.QueryAsync(db => db.FieldingLines
            .Where(l => l.DoublePlays > 0).ToListAsync());

        // The box score's own team total for indp in this game is 1.
        Assert.Equal(3, doublePlays.Count);
        Assert.All(doublePlays, l => Assert.Equal(1, l.DoublePlays));

        // The same shape on sba, and the clearest arithmetic in the game: the two teams'
        // official fielding totals claim four bases stolen between them, and the players'
        // own lines add to eight, because each steal is charged to the catcher who was
        // behind it and to the pitcher who was on the mound for it.
        var stolenOn = await site.QueryAsync(db => db.FieldingLines
            .Where(l => l.StolenBasesAllowed > 0).ToListAsync());
        Assert.Equal(8, stolenOn.Sum(l => l.StolenBasesAllowed));
    }

    /// <summary>
    /// The point of the whole design. Gianelloni's derived batting cannot be proved
    /// against this snapshot, so her batting line is withheld — and her fielding, which
    /// was never ours to prove, is published beside the hole where it went.
    /// </summary>
    [Fact]
    public async Task AWithheldBattingLine_DoesNotCostHerHerFielding()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(CorruptedBoxscore);

        var html = await site.GetPageAsync($"/players/{GianelloniId}");

        Assert.Contains("-withheld", html);
        Assert.DoesNotContain("data-season-batting", html);
        Assert.Equal(
            ["2B", "1", "4", "0", "4", "0", "0", "1.000", "0", "0", "0"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-season-fielding")));
    }

    /// <summary>
    /// The gate the derived aggregates never needed. An official fielding row is written
    /// from a game's first in-progress snapshot, so without an explicit finality check a
    /// season total would grow while the game was still being played — and then change
    /// again when it finished.
    /// </summary>
    [Fact]
    public async Task AGameStillBeingPlayed_ContributesNoSeasonFieldingTotal()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(InProgressGamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosInProgress);

        // The per-game rows are there — they are what the box score page renders.
        Assert.NotEqual(0, await site.QueryAsync(db => db.FieldingLines.CountAsync()));
        Assert.Equal(0, await site.QueryAsync(db => db.SeasonFieldingLines.CountAsync()));

        var html = await site.GetPageAsync($"/players/{GianelloniId}");
        Assert.DoesNotContain("data-season-fielding", html);

        // And it arrives whole when the game does.
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosFinal);
        Assert.NotEqual(0, await site.QueryAsync(db => db.SeasonFieldingLines.CountAsync()));
        Assert.Contains("data-season-fielding", await site.GetPageAsync($"/players/{GianelloniId}"));
    }

    /// <summary>
    /// A player who moved during a game keeps both positions, in the order she played
    /// them. The provider slash-joins them itself, so the aggregate splits them back out
    /// and counts each — otherwise she would own a position called "p/cf".
    /// </summary>
    [Fact]
    public async Task PositionsPlayed_KeepEveryPositionSheAppearedAt()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var season = await site.QueryAsync(db => db.SeasonFieldingLines
            .Include(l => l.Player)
            .SingleAsync(l => l.Player!.ProviderId == WhitmoreId));

        Assert.Equal("p/cf", season.Positions);

        // Cased where it is read, not where it is stored — a scorecard prints P/CF.
        Assert.Contains("P/CF", HtmlAssert.Cells(
            HtmlAssert.Table(await site.GetPageAsync($"/players/{WhitmoreId}"), "data-season-fielding")));
    }

    private static async Task<SiteHarness> StartWithFinalAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosFinal);
        return site;
    }

    private static Task<string> ReadFixtureAsync(string fixtureFileName) =>
        File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureFileName));
}
