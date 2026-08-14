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
        var parsed = await ParsedAsync();

        var moved = parsed.Count(game => game.ScheduledStart != served[game.GameId]);
        var unmoved = parsed.Count(game => game.ScheduledStart == served[game.GameId]);

        Assert.Equal(4, unmoved);
        Assert.Equal(parsed.Count - 4, moved);
        Assert.All(parsed, game =>
            Assert.True(
                game.ScheduledStart == served[game.GameId]
                || game.ScheduledStart == served[game.GameId]!.Value.AddHours(1)));
    }

    [Fact]
    public async Task TheCorrectedStart_IsWhatTheWindowsAreMeasuredFrom()
    {
        // The point of the exercise: half an hour before the served start is still 90
        // minutes before first pitch, which is outside the 45-minute pre-game lead.
        var game = await EntryAsync(DefaultZoneGameId);
        var halfAnHourBeforeTheServedStart = DateTimeOffset.Parse("2026-08-06T22:00:00Z");
        var halfAnHourBeforeTheRealStart = DateTimeOffset.Parse("2026-08-06T23:00:00Z");

        Assert.Equal(
            CaptureIntent.None,
            Schedule.IntentFor(game, halfAnHourBeforeTheServedStart, TimeSpan.FromDays(7)));
        Assert.Equal(
            CaptureIntent.Live,
            Schedule.IntentFor(game, halfAnHourBeforeTheRealStart, TimeSpan.FromDays(7)));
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
