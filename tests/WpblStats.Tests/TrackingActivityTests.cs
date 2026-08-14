using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;
using WpblStats.Core.Presto;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// TrackMan tracking activities arrive inside the boxscore payload, days after a game is
/// final, and the provider serves only the most recent 200 — earlier activities fall off
/// the list while remaining perfectly good data (api-recon, "TrackMan"). So tracking rows
/// accumulate: an activity absent from the newest snapshot is the cap at work, never a
/// correction to erase (issue #55).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class TrackingActivityTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string GameId = "8alsgvzc90ypwphl";
    private const string TrackedBoxscore = "boxscore-8alsgvzc90ypwphl-20260803T164856Z.json";
    private const string RolledBoxscore = "boxscore-8alsgvzc90ypwphl-tracking-rolled.json";
    private const string StaleClockBoxscore = "boxscore-8alsgvzc90ypwphl-tracking-stale-clock.json";

    private const string TrackedKey = $"rest/boxscore/{GameId}/20260803T164856Z.json";
    private const string RolledKey = $"rest/boxscore/{GameId}/20260806T220005Z.json";
    private const string StaleClockKey = $"rest/boxscore/{GameId}/20260802T000005Z.json";

    private const string Session = "74aea5da-540e-4bf8-9d77-7a75846afa21";
    private const string PitchActivityId = $"{Session}:8bcc14cd-20c1-4d09-976b-ae7d8ca1ff40";
    private const string HitActivityId = $"{Session}:975fb255-9da2-48ff-aaf8-a6edd77520a8";
    private const string UnplacedActivityId = $"{Session}:fae04455-d18a-4798-83fa-3d2bfafb941c";
    private const string ChangedActivityId = $"{Session}:870b0dfb-71d1-4188-8fed-005110c748f7";
    private const string AddedActivityId = $"{Session}:11111111-2222-3333-4444-555555555555";

    [Fact]
    public async Task Parse_ReadsTrackingActivities()
    {
        var payload = BoxscorePayload.Parse(await ReadFixtureAsync(TrackedBoxscore));

        Assert.Equal(200, payload.TrackingActivities.Count);

        var pitch = payload.TrackingActivities.Single(a => a.ActivityId == PitchActivityId);
        Assert.Equal("trackman", pitch.TrackingSource);
        Assert.Equal(Session, pitch.SessionId);
        Assert.Equal("8bcc14cd-20c1-4d09-976b-ae7d8ca1ff40", pitch.PlayId);
        Assert.Equal("rest_reconciliation", pitch.EventType);
        Assert.Equal("pitch", pitch.Kind);
        Assert.Equal(219, pitch.Sequence);
        Assert.Equal(DateTimeOffset.Parse("2026-08-02T01:05:49.43575Z"), pitch.OccurredAt);
        Assert.Equal(4, pitch.Inning);
        Assert.Equal(InningHalf.Top, pitch.Half);
        Assert.Equal("n4n9isveqnhvmxn1", pitch.PitcherProviderId);
        Assert.Equal("Kim, Rakyung", pitch.PitcherName);
        Assert.Equal("puw0xequvfn0dua3", pitch.BatterProviderId);
        Assert.Equal("Fastball", pitch.PitchType);
        Assert.Equal(70.7023, pitch.ReleaseSpeed);
        Assert.Equal(1936.7773, pitch.SpinRateRpm);
        Assert.Equal(5.67178, pitch.Extension);
        Assert.Equal(-45.13758, pitch.VerticalBreak);
        Assert.Equal(-3.23532, pitch.HorizontalBreak);
        Assert.Equal(1.19814, pitch.PlateLocationHeight);
        Assert.Equal(0.17601, pitch.PlateLocationSide);
        Assert.Equal("mph", pitch.SpeedUnit);
        Assert.Equal("feet", pitch.DistanceUnit);
        Assert.Null(pitch.ExitSpeed);
        Assert.Null(pitch.Distance);

        // A hit activity carries the contact measurements — and the pitch that produced
        // it, so the two sets coexist on one activity.
        var hit = payload.TrackingActivities.Single(a => a.ActivityId == HitActivityId);
        Assert.Equal("hit", hit.Kind);
        Assert.Equal("Undefined", hit.HitType);
        Assert.Equal(70.67222, hit.ExitSpeed);
        Assert.Equal(52.952305, hit.LaunchAngleDeg);
        Assert.Equal(107.37052, hit.HorizontalAngleDeg);
        Assert.Equal(70.28143, hit.ReleaseSpeed);
        Assert.Null(hit.Distance);
        // The Presto pitcher id is absent on this one; the TrackMan-side id is not.
        Assert.Equal("", hit.PitcherProviderId);
        Assert.Equal("Foxx, Maggie", hit.PitcherName);

        // A quarter of the activities carry no inning, half, or matchup at all.
        var unplaced = payload.TrackingActivities.Single(a => a.ActivityId == UnplacedActivityId);
        Assert.Null(unplaced.Inning);
        Assert.Null(unplaced.Half);
        Assert.Equal("", unplaced.BatterProviderId);
        Assert.Equal("", unplaced.BatterName);
        Assert.Equal("", unplaced.PitchType);
    }

    [Fact]
    public async Task Parse_PayloadWithoutTracking_HasNone()
    {
        var payload = BoxscorePayload.Parse(
            await ReadFixtureAsync("boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json"));

        Assert.Empty(payload.TrackingActivities);
    }

    [Fact]
    public async Task Ingest_AccumulatesActivities_AcrossCappedSnapshots()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(TrackedBoxscore, TrackedKey);

        // The next snapshot's list has rolled: two early activities fell off the cap,
        // one was corrected, one new one arrived.
        await site.IngestBoxscoreAsync(RolledBoxscore, RolledKey);

        var rows = await site.QueryAsync(db => db.TrackingActivities
            .Where(t => t.Game!.ProviderId == GameId).ToListAsync());

        Assert.Equal(201, rows.Count);

        // Fell off the cap: still here, still crediting the snapshot that carried it.
        var survivor = rows.Single(t => t.ActivityId == PitchActivityId);
        Assert.Equal(TrackedKey, survivor.SnapshotKey);

        // Corrected: the newest snapshot's value, and its key.
        var changed = rows.Single(t => t.ActivityId == ChangedActivityId);
        Assert.Equal(71.5, changed.ReleaseSpeed);
        Assert.Equal(RolledKey, changed.SnapshotKey);

        Assert.Contains(rows, t => t.ActivityId == AddedActivityId);
    }

    [Fact]
    public async Task Ingest_IsIdempotent()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        await site.IngestBoxscoreAsync(TrackedBoxscore, TrackedKey);
        await site.IngestBoxscoreAsync(TrackedBoxscore, TrackedKey);

        var count = await site.QueryAsync(db => db.TrackingActivities.CountAsync());
        Assert.Equal(200, count);
    }

    [Fact]
    public async Task SnapshotsIngestedOutOfOrder_AccumulateWithoutRegressing()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        // The same two snapshots as above, ingested newest-first — what a late-arriving
        // archive object does. Both carry the *same* source_updated_at, because
        // reconciliation never advances it (caveat 20), so only the Archive key can rank
        // them: the older-keyed snapshot must add what the cap rolled away and overwrite
        // nothing.
        await site.IngestBoxscoreAsync(RolledBoxscore, RolledKey);
        await site.IngestBoxscoreAsync(TrackedBoxscore, TrackedKey);

        var count = await site.QueryAsync(db => db.TrackingActivities.CountAsync());
        Assert.Equal(201, count);

        var changed = await site.QueryAsync(db =>
            db.TrackingActivities.SingleAsync(t => t.ActivityId == ChangedActivityId));
        Assert.Equal(71.5, changed.ReleaseSpeed);
        Assert.Equal(RolledKey, changed.SnapshotKey);
    }

    [Fact]
    public async Task SnapshotWithAStaleClock_StillContributesActivities()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(RolledBoxscore, RolledKey);

        // This one the provider's clock *does* rank as older, so its stats are refused —
        // but it holds the two activities the cap rolled away, and those are still the
        // only copy anyone has.
        await site.IngestBoxscoreAsync(StaleClockBoxscore, StaleClockKey);

        var count = await site.QueryAsync(db => db.TrackingActivities.CountAsync());
        Assert.Equal(201, count);

        var game = await site.QueryAsync(db =>
            db.Games.SingleAsync(g => g.ProviderId == GameId));
        Assert.Equal(RolledKey, game.BoxscoreSnapshotKey);
    }

    private static Task<string> ReadFixtureAsync(string fixtureFileName) =>
        File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureFileName));
}

/// <summary>
/// The same rows from the other end: <c>GET /v1/games/&lt;id&gt;/activity</c> serves the
/// complete list the boxscore embed caps at 200, captured page by page under
/// <c>rest/activity/</c> (issue #85). The items are the embed's field for field, so this
/// is about the envelope, the paging, and what happens where the two prefixes meet in one
/// accumulate-only table — not about a second mapping.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class TrackingActivityFeedTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";

    /// <summary>The game the complete-list fixture belongs to: 384 activities, innings 1–7.</summary>
    private const string GameId = "qk2oug9ikob2a1hl";
    private const string ActivityFixture = "activity-qk2oug9ikob2a1hl-20260810T131209Z.json";
    private const string ActivityKey = $"rest/activity/{GameId}/20260810T131209.000000Z-000000.json";
    private const string Boxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    /// <summary>What the provider serves for a game tracking has not reached — most of the prefix.</summary>
    private const string EmptyEnvelope = """{"activity":[],"count":0}""";

    /// <summary>An inning-7 pitch put in play, so it carries both measurement sets.</summary>
    private const string PutInPlayActivityId =
        "075fe3af-0c42-4553-8ffc-f0861a43922b:a3edc5de-4f93-44ae-aaf9-6667ce106d19";

    // The other tracked game, whose two boxscore fixtures differ by one corrected activity
    // — the pair that says which prefix wins when both hold the same row.
    private const string OtherGameId = "8alsgvzc90ypwphl";
    private const string TrackedBoxscore = "boxscore-8alsgvzc90ypwphl-20260803T164856Z.json";
    private const string RolledBoxscore = "boxscore-8alsgvzc90ypwphl-tracking-rolled.json";
    private const string TrackedKey = $"rest/boxscore/{OtherGameId}/20260803T164856Z.json";
    private const string ChangedActivityId =
        "74aea5da-540e-4bf8-9d77-7a75846afa21:870b0dfb-71d1-4188-8fed-005110c748f7";

    [Fact]
    public async Task Parse_ReadsTheCompleteListOutOfItsEnvelope()
    {
        var payload = TrackingActivityPayload.Parse(await ReadFixtureAsync(ActivityFixture), ActivityKey);

        // Nearly twice the 200 the boxscore embed can ever hold, which is the whole point.
        Assert.Equal(384, payload.Activities.Count);
        // Nothing in the envelope names the game; the archive key does.
        Assert.Equal(GameId, payload.GameId);

        var putInPlay = payload.Activities.Single(a => a.ActivityId == PutInPlayActivityId);
        Assert.Equal("trackman", putInPlay.TrackingSource);
        Assert.Equal("rest_reconciliation", putInPlay.EventType);
        Assert.Equal("pitch", putInPlay.Kind);
        Assert.Equal(498, putInPlay.Sequence);
        Assert.Equal(DateTimeOffset.Parse("2026-08-03T02:18:54.793836Z"), putInPlay.OccurredAt);
        Assert.Equal(7, putInPlay.Inning);
        Assert.Equal(InningHalf.Bottom, putInPlay.Half);
        Assert.Equal("bpyqct4a85lh306g", putInPlay.PitcherProviderId);
        Assert.Equal("1000264616", putInPlay.TrackingPitcherId);
        Assert.Equal("Albayati, Jill", putInPlay.PitcherName);
        Assert.Equal("Paddison, Molly", putInPlay.BatterName);
        Assert.Equal("Fastball", putInPlay.PitchType);
        Assert.Equal("FlyBall", putInPlay.HitType);
        Assert.Equal(72.92843, putInPlay.ReleaseSpeed);
        Assert.Equal(67.92528, putInPlay.ExitSpeed);
        Assert.Equal(119.34458, putInPlay.Distance);
        Assert.Equal("mph", putInPlay.SpeedUnit);
        Assert.Equal("feet", putInPlay.DistanceUnit);
    }

    [Fact]
    public void Parse_EmptyEnvelope_HasNoActivities()
    {
        var payload = TrackingActivityPayload.Parse(EmptyEnvelope, ActivityKey);

        Assert.Empty(payload.Activities);
        Assert.Equal(GameId, payload.GameId);
    }

    [Fact]
    public async Task Parse_ObjectFiledUnderTheWrongGame_IsRefused()
    {
        var json = await ReadFixtureAsync(ActivityFixture);

        // Loud rather than quiet: every row would be attributed to a game that never
        // played them, and nothing downstream could tell.
        Assert.Throws<FormatException>(() => TrackingActivityPayload.Parse(
            json, $"rest/activity/{OtherGameId}/20260810T131209.000000Z-000000.json"));
    }

    [Fact]
    public void Parse_KeyThatNamesNoGame_IsRefused()
    {
        // An object dropped straight under the prefix. Counting slashes alone would read
        // this as a game called "activity" — and with the empty body, the common one here,
        // it would then ledger clean and say nothing at all.
        Assert.Throws<FormatException>(() => TrackingActivityPayload.Parse(
            EmptyEnvelope, "rest/activity/20260810T131209.000000Z-000000.json"));
    }

    [Fact]
    public async Task Ingest_LandsTheWholeGame_PastTheEmbedCap()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        // This game's boxscore carries no tracking at all, so every row below came from
        // the activity endpoint.
        await site.IngestBoxscoreAsync(Boxscore);

        await site.IngestTrackingActivityAsync(await ReadFixtureAsync(ActivityFixture), ActivityKey);

        var rows = await site.QueryAsync(db => db.TrackingActivities
            .Where(t => t.Game!.ProviderId == GameId).ToListAsync());

        Assert.Equal(384, rows.Count);
        Assert.All(rows, row => Assert.Equal(ActivityKey, row.SnapshotKey));

        // The stats snapshot is still the boxscore's; a tracking list is not a boxscore.
        var game = await site.QueryAsync(db => db.Games.SingleAsync(g => g.ProviderId == GameId));
        Assert.DoesNotContain("rest/activity/", game.BoxscoreSnapshotKey);
    }

    [Fact]
    public async Task Ingest_IsIdempotent()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        var json = await ReadFixtureAsync(ActivityFixture);

        await site.IngestTrackingActivityAsync(json, ActivityKey);
        await site.IngestTrackingActivityAsync(json, ActivityKey);

        Assert.Equal(384, await site.QueryAsync(db => db.TrackingActivities.CountAsync()));
    }

    [Fact]
    public async Task Ingest_EmptyList_IsANoOp_EvenForAGameNoIndexHasCreated()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        // No games index at all: capture files a dated "nothing yet" for every game in a
        // reconciliation window, and those must not queue up as failures forever.
        await site.IngestTrackingActivityAsync(EmptyEnvelope, ActivityKey);

        Assert.Equal(0, await site.QueryAsync(db => db.TrackingActivities.CountAsync()));
    }

    [Fact]
    public async Task Ingest_PagesOfOnePass_LandIndependently()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        // What capture writes when a list outruns one request: one stamp, one object per
        // page, each with its own ledger entry and no reassembly anywhere.
        const string stamp = "20260810T131209.000000Z";
        var json = await ReadFixtureAsync(ActivityFixture);
        await site.IngestTrackingActivityAsync(
            Page(json, 0, 200), $"rest/activity/{GameId}/{stamp}-000000.json");
        await site.IngestTrackingActivityAsync(
            Page(json, 200, 200), $"rest/activity/{GameId}/{stamp}-000200.json");

        Assert.Equal(384, await site.QueryAsync(db => db.TrackingActivities.CountAsync()));
    }

    [Fact]
    public async Task ActivityPage_OutranksAnOlderBoxscore_AndYieldsToANewerOne()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(TrackedBoxscore, TrackedKey);

        // A tracking page captured after that boxscore, carrying the provider's correction
        // to one of its activities. Which snapshot is newer is the capture stamp's to say
        // — comparing whole keys would rank every rest/activity/ object below every
        // rest/boxscore/ one on the prefix alone, and the correction would never land.
        var corrected = await ActivityEnvelopeAsync(RolledBoxscore);
        var newerKey = $"rest/activity/{OtherGameId}/20260806T220005.000000Z-000000.json";
        await site.IngestTrackingActivityAsync(corrected, newerKey);

        var changed = await site.QueryAsync(db =>
            db.TrackingActivities.SingleAsync(t => t.ActivityId == ChangedActivityId));
        Assert.Equal(71.5, changed.ReleaseSpeed);
        Assert.Equal(newerKey, changed.SnapshotKey);

        // And the same page captured *before* the boxscore only adds: it may not put the
        // old reading back.
        var older = await ActivityEnvelopeAsync(TrackedBoxscore);
        await site.IngestTrackingActivityAsync(
            older, $"rest/activity/{OtherGameId}/20260802T000005.000000Z-000000.json");

        changed = await site.QueryAsync(db =>
            db.TrackingActivities.SingleAsync(t => t.ActivityId == ChangedActivityId));
        Assert.Equal(71.5, changed.ReleaseSpeed);
        Assert.Equal(newerKey, changed.SnapshotKey);

        // The boxscore direction of the same rule, and the half a whole-key comparison
        // gets wrong the other way: re-ingesting the *older* boxscore — whose embed still
        // holds the uncorrected reading — must not take the row back either, however its
        // prefix sorts.
        await site.IngestBoxscoreAsync(TrackedBoxscore, TrackedKey);

        changed = await site.QueryAsync(db =>
            db.TrackingActivities.SingleAsync(t => t.ActivityId == ChangedActivityId));
        Assert.Equal(71.5, changed.ReleaseSpeed);
        Assert.Equal(newerKey, changed.SnapshotKey);

        // A boxscore captured after the page does win, and says so: a row's provenance
        // names whichever prefix last wrote it.
        var newestKey = $"rest/boxscore/{OtherGameId}/20260812T010203.000000Z.json";
        await site.IngestBoxscoreAsync(RolledBoxscore, newestKey);

        changed = await site.QueryAsync(db =>
            db.TrackingActivities.SingleAsync(t => t.ActivityId == ChangedActivityId));
        Assert.Equal(newestKey, changed.SnapshotKey);
    }

    [Fact]
    public async Task Site_IngestsArchivedActivityObjects_AsTheyArrive()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        const string gamesKey = "rest/games/20260803T031324Z.json";
        await site.ArchiveFixtureAsync(gamesKey, GamesSnapshot);
        await site.WaitForIngestAsync(gamesKey);

        // The prefix the ingest job polls, with the objects capture really writes: a page
        // of the complete list, and the empty body a game without tracking gets.
        await site.ArchiveFixtureAsync(ActivityKey, ActivityFixture);
        await site.ArchiveAsync(
            ("rest/activity/8m8qyyfytlcngh7s/20260810T131210.000000Z-000000.json", EmptyEnvelope));
        await site.WaitForIngestAsync(ActivityKey);

        Assert.Equal(384, await site.QueryAsync(db => db.TrackingActivities.CountAsync()));
    }

    /// <summary>
    /// One page of an archived list, as capture's <c>limit</c>/<c>offset</c> paging would
    /// have filed it.
    /// </summary>
    private static string Page(string json, int offset, int limit)
    {
        using var document = JsonDocument.Parse(json);
        var page = document.RootElement.GetProperty("activity").EnumerateArray()
            .Skip(offset).Take(limit).Select(a => a.GetRawText()).ToList();

        // The provider's count has always equalled the page's own length (caveat 33), so
        // the last page's is short — writing the requested limit here would model a body
        // the endpoint has never served.
        return $$"""{"activity":[{{string.Join(",", page)}}],"count":{{page.Count}}}""";
    }

    /// <summary>
    /// A boxscore fixture's embedded tracking list, re-enveloped as the activity endpoint
    /// serves it. Sound because the two carry the same 34 keys field for field
    /// (api-recon, "TrackMan"), and it is the only way to put a known correction on both
    /// sides of the prefix boundary.
    /// </summary>
    private static async Task<string> ActivityEnvelopeAsync(string boxscoreFixture)
    {
        using var document = JsonDocument.Parse(await ReadFixtureAsync(boxscoreFixture));
        var list = document.RootElement.GetProperty("boxscore").GetProperty("tracking_activity");

        return $$"""{"activity":{{list.GetRawText()}},"count":{{list.GetArrayLength()}}}""";
    }

    private static Task<string> ReadFixtureAsync(string fixtureFileName) =>
        File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureFileName));
}
