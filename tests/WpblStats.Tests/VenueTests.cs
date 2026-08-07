using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Presto;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The games index carries venue and time-zone context inside <c>presto_data</c> —
/// hand-typed per event, filled for only some games, and inconsistent when filled
/// (api-recon caveat 5). We store the strings verbatim on the game, each snapshot's
/// values under that snapshot's provenance stamp (issue #55).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class VenueTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string BlankedSnapshot = "games-index-venue-blanked.json";
    private const string VenueGameId = "qk2oug9ikob2a1hl";
    private const string BareGameId = "8alsgvzc90ypwphl";

    [Fact]
    public async Task Parse_LiftsVenueFieldsFromPrestoData()
    {
        var json = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", GamesSnapshot));

        var payload = GamesIndexPayload.Parse(json);

        var withVenue = payload.Games.Single(g => g.GameId == VenueGameId);
        Assert.Equal("Robin Roberts", withVenue.Venue);
        Assert.Equal("1415 N Grand Ave E", withVenue.VenueAddress);
        Assert.Equal("Springfield", withVenue.VenueCity);
        Assert.Equal("Il", withVenue.VenueState);
        Assert.Equal("62702", withVenue.VenueZip);
        Assert.Equal("America/Chicago", withVenue.TimeZone);

        // Most entries carry no venue at all, and their time zone is the provider's
        // Eastern default — not where the game is played.
        var bare = payload.Games.Single(g => g.GameId == BareGameId);
        Assert.Equal("", bare.Venue);
        Assert.Equal("", bare.VenueAddress);
        Assert.Equal("America/New_York", bare.TimeZone);
    }

    [Fact]
    public async Task Ingest_StoresVenueOnTheGame()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        var game = await site.QueryAsync(db =>
            db.Games.SingleAsync(g => g.ProviderId == VenueGameId));

        Assert.Equal("Robin Roberts", game.Venue);
        Assert.Equal("1415 N Grand Ave E", game.VenueAddress);
        Assert.Equal("Springfield", game.VenueCity);
        Assert.Equal("Il", game.VenueState);
        Assert.Equal("62702", game.VenueZip);
        Assert.Equal("America/Chicago", game.TimeZone);
    }

    [Fact]
    public async Task VenueFollowsTheSnapshotTheGameIsStampedWith()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot, "rest/games/20260803T031324Z.json");

        // The same entry later arrives with every venue field blanked. Keeping the old
        // string would leave the row holding one snapshot's venue under another's
        // provenance stamp; the stamp wins, and the Archive keeps the older bytes.
        await site.IngestGamesIndexAsync(BlankedSnapshot, "rest/games/20260806T000000Z.json");

        var game = await site.QueryAsync(db =>
            db.Games.SingleAsync(g => g.ProviderId == VenueGameId));

        Assert.Equal("", game.Venue);
        Assert.Equal("", game.VenueAddress);
        Assert.Equal("rest/games/20260806T000000Z.json", game.GamesIndexSnapshotKey);

        // Time zone is not part of the blanking: the feed always sends one, defaulting
        // to Eastern rather than emptying the field.
        Assert.Equal("America/Chicago", game.TimeZone);
    }
}
