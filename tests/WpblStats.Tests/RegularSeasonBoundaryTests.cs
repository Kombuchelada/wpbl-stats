using Microsoft.EntityFrameworkCore;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// When the regular season ended, as a fact stored on the season (ADR-0012, issue #211).
/// Nothing renders it yet — it is the input the phase classification rests on — so these
/// go through the harness's database escape hatch, the way <c>MultiSeasonTests</c> asserts
/// what a page cannot show.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class RegularSeasonBoundaryTests(PostgresFixture postgres)
{
    /// <summary>
    /// The whole 2026 schedule as the feed served it on the fourth of September, in the two
    /// pages one poll takes past the fiftieth entry (api-recon caveat 48). Ingested so a
    /// season row exists at all, and so the league's records have games to join to.
    /// </summary>
    private const string WholeSeasonFirstPage = "games-index-20260904T003617Z-000000.json";

    private const string WholeSeasonTailPage = "games-index-20260904T003617Z-000050.json";

    private const string SecondSeasonSnapshot = "games-index-second-season.json";

    private const string Venues = "wp-venues-20260807T212528Z.json";
    private const string Teams = "wp-teams-20260807T212528Z.json";

    /// <summary>
    /// The league's records of 2026-08-10: thirty tagged <c>game_type-regular-season</c>,
    /// the last of them 2026-09-06, plus <c>Playoffs Game 1</c> dated 2026-09-09 and tagged
    /// nothing at all. The postseason fixture is the point of using this one — a collection
    /// that already runs past the boundary must not push the boundary along with it.
    /// </summary>
    private const string RecordsIncludingAPlayoffFixture = "wp-games-20260810T132353Z.json";

    /// <summary>
    /// The same collection as the league publishes it now: 41 records, and the eleven
    /// postseason fixtures tagged at last — each under its round <em>and</em> under
    /// <c>postseason</c>, running to 2026-09-22. This is the shape every capture from here
    /// on will have, and the one where an excluded term has to be excluded on purpose
    /// rather than by having no term at all.
    /// </summary>
    private const string RecordsWithThePostseasonTagged = "wp-games-20260905T030100Z.json";

    private const string InauguralSeasonId = "c9sgab9f9yx00z75";
    private const string SecondSeasonId = "x2027seasonx0001";

    /// <summary>The last regular-season game of the inaugural season.</summary>
    private static readonly DateOnly LastRegularSeasonGame = new(2026, 9, 6);

    /// <summary>
    /// What the Presto feed calls the season's end (api-recon § "Season id"): the outer
    /// bound of the whole competition, two months past the Championship. Staged as the
    /// stored value below so that a test which merely found the right answer already there
    /// cannot pass — the league's records have to overwrite it.
    /// </summary>
    private static readonly DateOnly TheFeedsSeasonEndDate = new(2026, 11, 15);

    [Fact]
    public async Task TheLeaguesOwnRecords_SettleWhenTheRegularSeasonEnded()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(WholeSeasonFirstPage);
        await site.IngestGamesIndexAsync(WholeSeasonTailPage);
        await site.ExecuteAsync(async db =>
            (await db.Seasons.SingleAsync(s => s.ProviderId == InauguralSeasonId))
            .RegularSeasonEnd = TheFeedsSeasonEndDate);

        await site.IngestLeagueRecordsAsync(Venues, Teams, RecordsIncludingAPlayoffFixture);

        Assert.Equal(LastRegularSeasonGame, await BoundaryAsync(site, InauguralSeasonId));
    }

    /// <summary>
    /// And a postseason record that says what it is does not move the boundary either. The
    /// test above proves an <em>untagged</em> record cannot, which is the weaker claim: a
    /// record in no term is excluded by having nothing to match. Here eleven records are
    /// filed under <c>playoffs</c>, <c>championship</c> and <c>postseason</c>, and the last
    /// of them is a fortnight past the boundary — so the term has to be read and the wrong
    /// ones left out, which is the whole of what the derivation does.
    /// </summary>
    [Fact]
    public async Task ThePostseasonFixtures_DoNotPushTheBoundaryPastTheRegularSeason()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(WholeSeasonFirstPage);
        await site.IngestGamesIndexAsync(WholeSeasonTailPage);
        // The latest date in the collection, which is Championship Game 5 — what a
        // derivation that read the dates and not the terms would arrive at.
        await site.ExecuteAsync(async db =>
            (await db.Seasons.SingleAsync(s => s.ProviderId == InauguralSeasonId))
            .RegularSeasonEnd = new DateOnly(2026, 9, 22));

        await site.IngestLeagueRecordsAsync(Venues, Teams, RecordsWithThePostseasonTagged);

        Assert.Equal(LastRegularSeasonGame, await BoundaryAsync(site, InauguralSeasonId));
    }

    /// <summary>
    /// The league's site being unreachable — or simply not captured yet, which is the same
    /// thing for a day — leaves the season with a recorded human judgement rather than with
    /// silence. Curation is what makes that possible (<c>Curation/RegularSeasonBoundary</c>,
    /// following <c>ScheduledStartCorrection</c>).
    /// </summary>
    [Fact]
    public async Task BeforeAnyLeagueRecordsAreRead_TheSeasonHoldsTheCuratedBoundary()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(WholeSeasonFirstPage);

        Assert.Equal(LastRegularSeasonGame, await BoundaryAsync(site, InauguralSeasonId));
    }

    /// <summary>
    /// And it is a judgement about one named season, not a constant: a season nobody has
    /// curated and whose records nobody has read holds nothing, which is the honest answer
    /// and the one a classifier can tell apart from a date.
    /// </summary>
    [Fact]
    public async Task ASeasonTheCurationDoesNotName_HoldsNoBoundary()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(SecondSeasonSnapshot);

        Assert.Null(await BoundaryAsync(site, SecondSeasonId));
    }

    private static Task<DateOnly?> BoundaryAsync(SiteHarness site, string seasonProviderId) =>
        site.QueryAsync(async db => await db.Seasons
            .Where(s => s.ProviderId == seasonProviderId)
            .Select(s => s.RegularSeasonEnd)
            .SingleAsync());
}
