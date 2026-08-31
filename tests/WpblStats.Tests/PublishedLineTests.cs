using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Derived;
using WpblStats.Core.Domain;
using WpblStats.Core.Presto;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The line that actually publishes (ADR-0011, issue #166): derived where reconciliation
/// proved it, the league's own figures where it could not. Every test here is about the
/// choice itself — which record won, and what the row it produced holds — and none of them
/// about a reader; what the aggregates and the pages built on these rows do with them is
/// <c>PublishedFigureTests</c>.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PublishedLineTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosFinal = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    // The same game two and a half hours earlier, in the top of the third — index and box
    // score both, because a game's status is the index's to say.
    private const string InProgressGamesSnapshot = "games-index-20260803T004813Z.json";
    private const string SfBosInProgress = "boxscore-qk2oug9ikob2a1hl-20260803T004813Z.json";

    // The same final with Gianelloni's official hits tampered 3 → 4: one disagreement, it
    // names her, and it is about her batting. Her batting is the fallback and nothing else is.
    private const string GianelloniHits = "boxscore-corrupted-gianelloni-hits.json";

    // The same final with a team total tampered instead — Boston's hits 2 → 3. Nobody's
    // line in particular disagrees, so the whole game falls back to the league's figures.
    private const string TeamHits = "boxscore-corrupted-team-hits.json";

    private const string GianelloniId = "v3d0akr1chosb9hc";
    private const string WhitmoreId = "5htcb87cbshse09e";
    private const string EckertId = "wqe4emzjph7jjxbe";
    private const string GutierrezId = "0unpm1ekzapebqws";
    private const string HastingsId = "inhlf16towxd1rlv";
    private const string PadghamId = "0bmjr7fj9cu71yvt";

    [Fact]
    public void CleanGame_PublishesEveryLineAsDerived()
    {
        var published = Choose(SfBosFinal);

        Assert.NotEmpty(published.Batting);
        Assert.NotEmpty(published.Pitching);
        Assert.All(published.Batting, line => Assert.Equal(LineSource.Derived, line.Source));
        Assert.All(published.Pitching, line => Assert.Equal(LineSource.Derived, line.Source));
    }

    /// <summary>
    /// The published set is the derived set, player for player, when everything proves —
    /// so a clean game publishes exactly what it did before ADR-0011, under a new name.
    /// </summary>
    [Fact]
    public void CleanGame_PublishesTheSamePlayersTheDerivationDid()
    {
        var payload = Load(SfBosFinal);
        var proved = Reconciliation.Reconcile(payload).Publishable!;
        var published = PublishedLines.Choose(payload, proved);

        Assert.Equal(
            proved.Batting.Select(b => b.PlayerProviderId).Order(),
            published.Batting.Select(b => b.PlayerProviderId).Order());
        Assert.Equal(
            proved.Pitching.Select(p => p.PlayerProviderId).Order(),
            published.Pitching.Select(p => p.PlayerProviderId).Order());
    }

    /// <summary>
    /// The per-line fallback: one player's batting could not be proved, so hers is the
    /// league's — carrying the league's figure, which is the tampered one — and every
    /// other line in the game is still derived.
    /// </summary>
    [Fact]
    public void AnUnprovedLine_PublishesTheLeaguesFiguresForThatLineAlone()
    {
        var published = Choose(GianelloniHits);

        var gianelloni = published.Batting.Single(b => b.PlayerProviderId == GianelloniId);
        Assert.Equal(LineSource.League, gianelloni.Source);
        Assert.Equal(4, gianelloni.Hits);

        Assert.All(
            published.Batting.Where(b => b.PlayerProviderId != GianelloniId),
            line => Assert.Equal(LineSource.Derived, line.Source));
        Assert.All(published.Pitching, line => Assert.Equal(LineSource.Derived, line.Source));
    }

    /// <summary>
    /// A disagreement naming the game rather than a player: nothing derived from that
    /// narrative can be trusted, so every line in it publishes the league's figures —
    /// where before ADR-0011 the whole game published nothing.
    /// </summary>
    [Fact]
    public void GameScopedDisagreement_PublishesTheWholeGameFromTheLeague()
    {
        var published = Choose(TeamHits);

        Assert.NotEmpty(published.Batting);
        Assert.NotEmpty(published.Pitching);
        Assert.All(published.Batting, line => Assert.Equal(LineSource.League, line.Source));
        Assert.All(published.Pitching, line => Assert.Equal(LineSource.League, line.Source));
    }

    /// <summary>
    /// The one figure the box score does not carry, reconstructed as AB+BB+HBP+SF+SH
    /// rather than left blank (ADR-0011). Whitmore's fallback line exercises three of the
    /// five terms; Hastings' is a plate appearance with no at-bat in it at all.
    /// </summary>
    [Fact]
    public void LeagueLine_ReconstructsPlateAppearances()
    {
        var published = Choose(TeamHits);

        // ab 3, bb 1, sf 1.
        var whitmore = published.Batting.Single(b => b.PlayerProviderId == WhitmoreId);
        Assert.Equal(5, whitmore.PlateAppearances);

        // ab 0, hbp 1 — she reached, so her line is published and her PA is 1.
        var hastings = published.Batting.Single(b => b.PlayerProviderId == HastingsId);
        Assert.Equal(1, hastings.PlateAppearances);
    }

    /// <summary>
    /// A line the league published saying she did nothing is not a line: a substitute who
    /// entered and never completed a plate appearance still gets an explicitly all-zero
    /// official batting line (api-recon caveat 26), and publishing it would count as a
    /// game played. Her pitching, which is a real appearance, publishes regardless.
    /// </summary>
    [Fact]
    public void LeagueLine_SkipsAnOfficialLineThatRecordsNothing()
    {
        var published = Choose(TeamHits);

        // Eckert relieved and never batted: no batting line, and a pitching one.
        Assert.DoesNotContain(published.Batting, b => b.PlayerProviderId == EckertId);
        Assert.Contains(published.Pitching, p => p.PlayerProviderId == EckertId);

        // Gutierrez was carded and did neither.
        Assert.DoesNotContain(published.Batting, b => b.PlayerProviderId == GutierrezId);
        Assert.DoesNotContain(published.Pitching, p => p.PlayerProviderId == GutierrezId);
    }

    /// <summary>Innings arrive as the provider's thirds-notation string; the row holds outs.</summary>
    [Fact]
    public void LeagueLine_ConvertsInningsToOuts()
    {
        var published = Choose(TeamHits);

        // Padgham's ip is "2.2" — two innings and two thirds.
        Assert.Equal(8, published.Pitching.Single(p => p.PlayerProviderId == PadghamId).Outs);
    }

    /// <summary>
    /// A clean final writes one published line per derived line, every one of them the
    /// derivation's — the table is a resolution of the choice, not a second derivation.
    /// </summary>
    [Fact]
    public async Task Ingest_WritesADerivedPublishedLineForEveryLineItProved()
    {
        await using var site = await StartAsync(SfBosFinal);

        var (published, derived) = await site.QueryAsync(async db => (
            await db.PublishedBattingLines.ToListAsync(),
            await db.DerivedBattingLines.CountAsync()));

        Assert.Equal(derived, published.Count);
        Assert.All(published, line => Assert.Equal(LineSource.Derived, line.Source));

        var pitching = await site.QueryAsync(db => db.PublishedPitchingLines.ToListAsync());
        Assert.NotEmpty(pitching);
        Assert.All(pitching, line => Assert.Equal(LineSource.Derived, line.Source));
    }

    /// <summary>
    /// The whole point of the table: a line the site could not prove publishes the
    /// league's figure for it, and the rest of the game is untouched.
    /// </summary>
    [Fact]
    public async Task Ingest_PublishesTheLeaguesFigureForAnUnprovedLine()
    {
        await using var site = await StartAsync(GianelloniHits);

        var line = await site.QueryAsync(db => db.PublishedBattingLines
            .Include(l => l.Player)
            .SingleAsync(l => l.Player!.ProviderId == GianelloniId));

        Assert.Equal(LineSource.League, line.Source);
        Assert.Equal(4, line.Hits);

        // PA has no official counterpart: ab 5 and nothing else that reaches base.
        Assert.Equal(5, line.PlateAppearances);

        var rest = await site.QueryAsync(db => db.PublishedBattingLines
            .Include(l => l.Player)
            .Where(l => l.Player!.ProviderId != GianelloniId)
            .ToListAsync());
        Assert.All(rest, other => Assert.Equal(LineSource.Derived, other.Source));
    }

    /// <summary>
    /// Neither source table is written to. <c>DerivedBattingLine</c> still means "derived
    /// from the play-by-play and proved", so a row in it is still evidence a derivation
    /// succeeded, and <c>BattingLine</c> still means "what the league published" — which
    /// is what makes the published row's <see cref="LineSource"/> readable at all.
    /// </summary>
    [Fact]
    public async Task Ingest_LeavesTheTwoSourceTablesMeaningWhatTheyDid()
    {
        await using var site = await StartAsync(GianelloniHits);

        var derived = await site.QueryAsync(db => db.DerivedBattingLines
            .Include(l => l.Player)
            .AnyAsync(l => l.Player!.ProviderId == GianelloniId));
        Assert.False(derived);

        var official = await site.QueryAsync(db => db.BattingLines
            .Include(l => l.Player)
            .SingleAsync(l => l.Player!.ProviderId == GianelloniId));
        Assert.Equal(4, official.Hits);
    }

    /// <summary>
    /// A game-scoped disagreement used to remove the game from every season total. Now
    /// every line in it publishes, all of them the league's.
    /// </summary>
    [Fact]
    public async Task Ingest_PublishesAQuarantinedGameFromTheLeague()
    {
        await using var site = await StartAsync(TeamHits);

        var (published, derived) = await site.QueryAsync(async db => (
            await db.PublishedBattingLines.ToListAsync(),
            await db.DerivedBattingLines.CountAsync()));

        Assert.Equal(0, derived);
        Assert.NotEmpty(published);
        Assert.All(published, line => Assert.Equal(LineSource.League, line.Source));
    }

    /// <summary>
    /// Nothing publishes before the game is final: the official lines move with every
    /// play, so a line taken from one mid-game is a figure that is about to change.
    /// </summary>
    [Fact]
    public async Task Ingest_PublishesNothingWhileTheGameIsStillBeingPlayed()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(InProgressGamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosInProgress);

        Assert.Empty(await site.QueryAsync(db => db.PublishedBattingLines.ToListAsync()));
        Assert.Empty(await site.QueryAsync(db => db.PublishedPitchingLines.ToListAsync()));
    }

    /// <summary>
    /// A correction the provider publishes later takes the line back off the league: the
    /// row is the same row, and its source changes with the snapshot the game is holding.
    /// </summary>
    [Fact]
    public async Task Ingest_TakesALineBackWhenALaterSnapshotProvesIt()
    {
        await using var site = await StartAsync(GianelloniHits);
        await site.IngestBoxscoreAsync(SfBosFinal);

        var line = await site.QueryAsync(db => db.PublishedBattingLines
            .Include(l => l.Player)
            .SingleAsync(l => l.Player!.ProviderId == GianelloniId));

        Assert.Equal(LineSource.Derived, line.Source);
        Assert.Equal(3, line.Hits);
    }

    private async Task<SiteHarness> StartAsync(string boxscoreFixture)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(boxscoreFixture);
        return site;
    }

    private static PublishedGame Choose(string fixtureFileName)
    {
        var payload = Load(fixtureFileName);
        return PublishedLines.Choose(payload, Reconciliation.Reconcile(payload).Publishable);
    }

    private static BoxscorePayload Load(string fixtureFileName) =>
        BoxscorePayload.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureFileName)));
}
