using System.Text;
using WpblStats.Capture;

namespace WpblStats.Tests;

/// <summary>
/// Capture's own reading of a schedule entry's start (issue #75). The feed renders the
/// start through whatever zone the entry happens to carry, which is the provider's
/// Eastern default on all but four entries (api-recon caveat 22), so capture applies the
/// same correction ingest does — and, because it is the irreplaceable half of the
/// pipeline (ADR-0003), falls back to the served instant whenever the correction has
/// nothing to go on rather than letting the parse get stricter.
/// </summary>
public sealed class CaptureScheduledStartTests
{
    private const string Snapshot = "games-index-20260803T004813Z.json";

    /// <summary>An entry nobody filled in: Eastern by default, so an hour early.</summary>
    private const string DefaultZoneGameId = "7e3ys466tbcontza";

    /// <summary>One of the four entries someone did fill in, and correct as it stands.</summary>
    private const string VenueZoneGameId = "gnja1cz7onrn3lmt";

    [Fact]
    public async Task AnEntryCarryingTheProvidersDefaultZone_IsReadAnHourLater()
    {
        var game = await EntryAsync(DefaultZoneGameId);

        // Served as 22:30Z, meaning 5:30 pm Central, which is 23:30Z.
        Assert.Equal(DateTimeOffset.Parse("2026-08-06T23:30:00Z"), game.ScheduledStart);
    }

    [Fact]
    public async Task AnEntryThatNamesTheVenuesZone_IsReadAsServed()
    {
        var game = await EntryAsync(VenueZoneGameId);

        Assert.Equal(DateTimeOffset.Parse("2026-08-02T23:30:00Z"), game.ScheduledStart);
    }

    [Fact]
    public async Task TheSnapshotSplitsTheWayTheZoneTagsPredict()
    {
        // The four entries someone filled in are the four that were right as sent; the
        // rest move by exactly an hour. Asserting the split rather than one game keeps
        // this honest about the whole schedule (api-recon caveat 22).
        var served = await ServedStartsAsync();

        // Only entries the feed actually gave a start for: an entry without one is not a
        // correction that did nothing, and must not be counted as though it were.
        var parsed = (await ParsedAsync())
            .Where(game => served[game.GameId] is not null)
            .ToList();

        Assert.Equal(served.Count, parsed.Count);
        Assert.Equal(4, parsed.Count(game => game.ScheduledStart == served[game.GameId]));
        Assert.Equal(parsed.Count - 4, parsed.Count(game => game.ScheduledStart != served[game.GameId]));
        Assert.All(parsed, game =>
        {
            // And the served value is kept beside the corrected one, unmoved, because the
            // pre-game lead is measured from whichever comes first.
            Assert.Equal(served[game.GameId], game.ServedStart);
            Assert.True(
                game.ScheduledStart == served[game.GameId]
                || game.ScheduledStart == served[game.GameId]!.Value.AddHours(1));
        });
    }

    [Fact]
    public async Task TheStaleCutoff_RunsFromTheCorrectedStart()
    {
        // The point of the exercise. This game is served as 22:30Z and really starts at
        // 23:30Z, so eight and a quarter hours after the served start is only seven and a
        // quarter hours into the game: inside the 8-hour cutoff, where the uncorrected
        // read had already let it go.
        var game = await EntryAsync(DefaultZoneGameId);
        var eightHoursAfterTheServedStart = DateTimeOffset.Parse("2026-08-07T06:45:00Z");

        Assert.Equal(
            CaptureIntent.Live,
            Schedule.IntentFor(game, eightHoursAfterTheServedStart, TimeSpan.FromDays(7)));
    }

    [Fact]
    public async Task TheConnection_StillLeadsTheServedStart_NotOnlyTheCorrectedOne()
    {
        // The safety half, and the reason the served start is kept on the record. The
        // correction assumes every game is played in one Central stadium, which is a
        // curated fact and not a rule; if it is ever wrong about an entry it is wrong an
        // hour late, and connecting after first pitch loses frames that do not come again.
        // So the lead runs from the earlier start and the old margin is unchanged.
        var game = await EntryAsync(DefaultZoneGameId);
        var halfAnHourBeforeTheServedStart = DateTimeOffset.Parse("2026-08-06T22:00:00Z");

        Assert.Equal(
            CaptureIntent.Live,
            Schedule.IntentFor(game, halfAnHourBeforeTheServedStart, TimeSpan.FromDays(7)));
    }

    [Fact]
    public async Task AGameStillDaysAway_IsStillNotConnectedTo()
    {
        // The guard on the branch above: leading the earlier of the two starts widens the
        // window by an hour, not indefinitely.
        var game = await EntryAsync(DefaultZoneGameId);
        var theDayBefore = DateTimeOffset.Parse("2026-08-05T22:00:00Z");

        Assert.Equal(
            CaptureIntent.None,
            Schedule.IntentFor(game, theDayBefore, TimeSpan.FromDays(7)));
    }

    [Theory]
    // No presto_data at all — the block the zone lives in is not guaranteed to be there.
    [InlineData("""{"game_id":"g","scheduled_start":"2026-08-06T22:30:00Z"}""")]
    // presto_data present, zone absent.
    [InlineData("""{"game_id":"g","scheduled_start":"2026-08-06T22:30:00Z","presto_data":{}}""")]
    // Zone present and empty, which is how an unfilled venue block could arrive.
    [InlineData("""{"game_id":"g","scheduled_start":"2026-08-06T22:30:00Z","presto_data":{"timeZone":""}}""")]
    // A zone no tz database has.
    [InlineData("""{"game_id":"g","scheduled_start":"2026-08-06T22:30:00Z","presto_data":{"timeZone":"Mars/Olympus_Mons"}}""")]
    // The wrong JSON type in either place: the schema is the provider's to change.
    [InlineData("""{"game_id":"g","scheduled_start":"2026-08-06T22:30:00Z","presto_data":{"timeZone":42}}""")]
    [InlineData("""{"game_id":"g","scheduled_start":"2026-08-06T22:30:00Z","presto_data":[]}""")]
    [InlineData("""{"game_id":"g","scheduled_start":"2026-08-06T22:30:00Z","presto_data":"America/Chicago"}""")]
    [InlineData("""{"game_id":"g","scheduled_start":"2026-08-06T22:30:00Z","presto_data":null}""")]
    public void WithNothingToCorrectFrom_TheServedInstantStands(string game)
    {
        var parsed = Assert.Single(Schedule.Parse(Body(game)));

        Assert.Equal(DateTimeOffset.Parse("2026-08-06T22:30:00Z"), parsed.ScheduledStart);
        Assert.Equal(DateTimeOffset.Parse("2026-08-06T22:30:00Z"), parsed.ServedStart);
    }

    [Theory]
    // A start the provider never set, and one that isn't a date, with a zone that would
    // otherwise correct: the entry still parses, and the start is simply unknown.
    [InlineData("""{"game_id":"g","presto_data":{"timeZone":"America/New_York"}}""")]
    [InlineData("""{"game_id":"g","scheduled_start":"","presto_data":{"timeZone":"America/New_York"}}""")]
    [InlineData("""{"game_id":"g","scheduled_start":"soon","presto_data":{"timeZone":"America/New_York"}}""")]
    [InlineData("""{"game_id":"g","scheduled_start":null,"presto_data":{"timeZone":"America/New_York"}}""")]
    public void AStartTheProviderNeverGave_StaysUnknown_AndTheEntrySurvives(string game)
    {
        var parsed = Assert.Single(Schedule.Parse(Body(game)));

        Assert.Equal("g", parsed.GameId);
        Assert.Null(parsed.ScheduledStart);
        Assert.Null(parsed.ServedStart);
    }

    private static byte[] Body(string game) =>
        Encoding.UTF8.GetBytes($$"""{"games":[{{game}}]}""");

    private static async Task<ScheduledGame> EntryAsync(string gameId) =>
        (await ParsedAsync()).Single(game => game.GameId == gameId);

    private static async Task<IReadOnlyList<ScheduledGame>> ParsedAsync() =>
        Schedule.Parse(await SnapshotAsync());

    /// <summary>The starts exactly as the feed served them, read without the correction,
    /// so the tests above compare against the payload rather than a copied constant.</summary>
    private static async Task<IReadOnlyDictionary<string, DateTimeOffset?>> ServedStartsAsync()
    {
        using var document = System.Text.Json.JsonDocument.Parse(await SnapshotAsync());
        return document.RootElement.GetProperty("games").EnumerateArray().ToDictionary(
            game => game.GetProperty("game_id").GetString()!,
            game => game.TryGetProperty("scheduled_start", out var start)
                    && start.ValueKind == System.Text.Json.JsonValueKind.String
                ? DateTimeOffset.Parse(start.GetString()!).ToUniversalTime()
                : (DateTimeOffset?)null);
    }

    private static Task<byte[]> SnapshotAsync() =>
        File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", Snapshot));
}
