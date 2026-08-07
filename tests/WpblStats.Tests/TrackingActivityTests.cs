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
