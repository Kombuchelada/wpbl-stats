using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Curation;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The feed renders a game's start through whatever time zone its schedule entry happens
/// to carry, and most entries carry the provider's Eastern default rather than the zone
/// the game is played in — so those starts arrive an hour early (api-recon caveat 22,
/// issue #73). Ingest re-stamps the wall clock in the venue's own zone.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ScheduledStartTests(PostgresFixture postgres)
{
    private const string Snapshot = "games-index-20260803T004813Z.json";

    /// <summary>An entry nobody filled in: Eastern by default, so an hour early.</summary>
    private const string DefaultZoneGameId = "8alsgvzc90ypwphl";

    /// <summary>One of the four entries someone did fill in, and correct as it stands.</summary>
    private const string VenueZoneGameId = "qk2oug9ikob2a1hl";

    [Theory]
    // The Eastern default over a Central game: 18:30 was meant, 22:30Z was sent.
    [InlineData("2026-08-06T22:30:00Z", "America/New_York", "2026-08-06T23:30:00Z")]
    // Daylight time is not the difference — Eastern is an hour ahead of the venue all year.
    [InlineData("2026-11-14T22:30:00Z", "America/New_York", "2026-11-14T23:30:00Z")]
    // An entry someone filled in already names the venue's zone; nothing to re-stamp.
    [InlineData("2026-08-05T23:30:00Z", "America/Chicago", "2026-08-05T23:30:00Z")]
    // A zone we can't resolve says nothing about what wall clock was meant, so the
    // provider's instant stands rather than being moved on a guess.
    [InlineData("2026-08-05T23:30:00Z", "", "2026-08-05T23:30:00Z")]
    [InlineData("2026-08-05T23:30:00Z", "Mars/Olympus_Mons", "2026-08-05T23:30:00Z")]
    public void Correction_RestampsTheWallClockInTheVenuesZone(
        string provider, string providerZone, string expected)
    {
        var corrected = ScheduledStartCorrection.Instant(DateTimeOffset.Parse(provider), providerZone);

        Assert.Equal(DateTimeOffset.Parse(expected), corrected);
    }

    [Fact]
    public void StartTheProviderNeverSet_StaysUnset()
    {
        Assert.Null(ScheduledStartCorrection.Instant(null, "America/New_York"));
    }

    [Fact]
    public async Task Ingest_StoresTheCorrectedStart()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(Snapshot);

        var games = await site.QueryAsync(db => db.Games.ToListAsync());

        Assert.Equal(
            DateTimeOffset.Parse("2026-08-01T22:00:00Z"),
            games.Single(g => g.ProviderId == DefaultZoneGameId).ScheduledStart);
        Assert.Equal(
            DateTimeOffset.Parse("2026-08-02T23:30:00Z"),
            games.Single(g => g.ProviderId == VenueZoneGameId).ScheduledStart);

        // The zone the correction read is stored as the provider sent it: the row says
        // what the feed said, and the start says when the game is.
        Assert.Equal("America/New_York", games.Single(g => g.ProviderId == DefaultZoneGameId).TimeZone);
    }

    [Fact]
    public async Task CorrectedStart_IsWhatThePageRenders()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(Snapshot);

        var row = HtmlAssert.TableRow(await site.GetHomePageAsync(), "data-game-id", DefaultZoneGameId);

        Assert.Contains("2026-08-01T22:00:00Z", row);
        Assert.DoesNotContain("2026-08-01T21:00:00Z", row);
    }
}
