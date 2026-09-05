using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WpblStats.Capture;
using WpblStats.Core.Archive;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// Capture, against a local fake Presto replaying real recorded traffic (issue #40). The
/// contract is byte-faithfulness: what the provider served is what the Archive holds,
/// over REST and over the websocket alike. Everything asserted here is about bytes on
/// disk and in the bucket — capture-first means the shape of what arrives is the
/// provider's business, not capture's.
/// </summary>
public sealed class CaptureTests
{
    private const string GameId = "qk2oug9ikob2a1hl";

    /// <summary>A game that exists only past the first page of the schedule.</summary>
    private const string TailGameId = "gstfxmwv1zkcza31";

    private const string ScheduleFixture = "presto-schedule-live.json";
    private const string BoxscoreFixture = "boxscore-qk2oug9ikob2a1hl-20260803T004813Z.json";
    private const string ActivityFixture = "activity-qk2oug9ikob2a1hl-20260810T131209Z.json";
    private const string SeasonId = "c9sgab9f9yx00z75";
    private const string StandingsFixture = "standings-c9sgab9f9yx00z75-20260809T021434Z.json";
    private const string FramesFixture = "presto-ws-frames.jsonl";
    private const string DirectoryFixture = "wp-players-20260805T190528Z.json";
    private const string GamesFixture = "wp-games-20260807T212528Z.json";
    private const string VenuesFixture = "wp-venues-20260807T212528Z.json";
    private const string TeamsFixture = "wp-teams-20260807T212528Z.json";
    private const string GameTypesFixture = "wp-game-types-20260905T165650Z.json";

    [Fact]
    public async Task RestResponses_AreArchivedExactlyAsServed()
    {
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        presto.Boxscores[GameId] = await FixtureBytesAsync(BoxscoreFixture);
        await using var capture = await CaptureHarness.StartAsync(presto);

        // The schedule poll, and the belt-and-braces boxscore snapshot for the game the
        // schedule says is live: both land under the Archive's key layout, byte for byte.
        Assert.Equal(presto.Schedule,
            await CaptureHarness.WaitForObjectAsync(capture.WorkingCopy, "rest/games/"));
        Assert.Equal(presto.Boxscores[GameId],
            await CaptureHarness.WaitForObjectAsync(capture.WorkingCopy, $"rest/boxscore/{GameId}/"));

        // Asked for as a page, from an offset, which is what makes the schedule walkable.
        Assert.Equal(("1000", "0"), presto.ScheduleRequests.First());
    }

    [Fact]
    public async Task AFullFirstPage_IsNotTakenForTheWholeSchedule()
    {
        // The bug this fixes, and the shape it had in production: `GET /v1/games` serves 50
        // entries when nothing tells it otherwise, and says nothing about the rest. The
        // season grew past 50 on 2026-08-30 and capture, ingest and the site all stopped
        // hearing about the tail — including a game that had already gone final
        // (api-recon caveat 48). A full page is a reason to ask again, never an answer.
        await using var presto = await FakePresto.StartAsync();
        presto.ServeSchedulePages(
            SchedulePage(0, 50),
            ScheduleWith((TailGameId, "In Progress - Top of 3rd", null)));
        await using var capture = await CaptureHarness.StartAsync(presto);

        // The game only the second page mentions gets a socket like any other: hearing the
        // tail at all is the whole of what was lost.
        await CaptureHarness.WaitForAsync(
            () => presto.Subscriptions.Contains($"game:{TailGameId},boxscore:{TailGameId}"),
            "a socket on the game past the first page");
    }

    [Fact]
    public async Task AScheduleOfSeveralPages_IsArchivedWhole()
    {
        await using var presto = await FakePresto.StartAsync();
        presto.ServeSchedulePages(SchedulePage(0, 50), SchedulePage(50, 50), SchedulePage(100, 8));
        await using var capture = await CaptureHarness.StartAsync(presto);

        await CaptureHarness.WaitForAsync(
            () => ScheduleKeys(capture).Count >= 3, "all three pages of the schedule");

        // A short page ends the walk: the second and third are asked for because the pages
        // before them were full, and no fourth is asked for because the third was not.
        Assert.Equal(["0", "100", "50"], presto.ScheduleRequests.Select(r => r.Offset).Distinct().Order(StringComparer.Ordinal));

        // The pages of one poll share a stamp and differ only by offset, so they sort into
        // the order they were served.
        var keys = ScheduleKeys(capture).Take(3).ToList();
        Assert.EndsWith("-000000.json", keys[0]);
        Assert.EndsWith("-000050.json", keys[1]);
        Assert.EndsWith("-000100.json", keys[2]);
        Assert.Equal(keys[0][..keys[0].LastIndexOf('-')], keys[2][..keys[2].LastIndexOf('-')]);
    }

    [Fact]
    public async Task AScheduleThatEndsOnAPageBoundary_IsWalkedToTheEmptyPageAfterIt()
    {
        // A schedule of exactly one full page cannot be told from one with more behind it
        // until the next page comes back empty. Stopping on the full page would be the same
        // truncation one page along, so the empty page is asked for and filed: it is the
        // provider saying the schedule ends there, on a day we can name.
        await using var presto = await FakePresto.StartAsync();
        presto.ServeSchedulePages(SchedulePage(0, 50));
        await using var capture = await CaptureHarness.StartAsync(presto);

        await CaptureHarness.WaitForAsync(
            () => ScheduleKeys(capture).Count >= 2, "the full page and the empty one after it");

        var keys = ScheduleKeys(capture).Take(2).ToList();
        Assert.EndsWith("-000000.json", keys[0]);
        Assert.EndsWith("-000050.json", keys[1]);
        Assert.Equal(
            """{"count":0,"games":[]}""",
            await File.ReadAllTextAsync(Path.Combine(capture.WorkingCopy, keys[1])));

        // And it stops there rather than walking on to the bound.
        await CaptureHarness.WaitForAsync(
            () => presto.ScheduleRequests.Count >= 4, "a second poll of both pages");
        Assert.Equal(["0", "50"], presto.ScheduleRequests.Select(r => r.Offset).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AProviderServingOneFullPageForever_IsStoppedAndSaysSo()
    {
        // The failure the bound is really for: a feed that ignores `offset` and answers
        // every request with page one. Walking twenty pages of it every minute would be
        // twenty ways of being told the same thing, so a full page that held nothing new
        // ends the walk — out loud, because a schedule that has stopped growing is exactly
        // what shipped silently the first time.
        var logs = new ServerLogCapture(LogLevel.Warning);
        var page = SchedulePage(0, 50);
        await using var presto = await FakePresto.StartAsync();
        presto.ServeSchedulePages(page, page);
        await using var capture = await CaptureHarness.StartAsync(
            presto, configureServices: services => services.AddSingleton<ILoggerProvider>(logs));

        await CaptureHarness.WaitForAsync(
            () => logs.Lines.Any(line => line.Contains("held nothing the pages before it did not")),
            "the line an operator is meant to act on");

        // Two requests, not twenty — and the repeat is still filed, because a page of a
        // pass that is missing is worse to leave behind than one that is a duplicate.
        Assert.Equal(["0", "50"], presto.ScheduleRequests.Select(r => r.Offset).Distinct().Order(StringComparer.Ordinal));
        var keys = ScheduleKeys(capture).Take(2).ToList();
        Assert.EndsWith("-000050.json", keys[1]);
        Assert.Equal(page, await File.ReadAllBytesAsync(Path.Combine(capture.WorkingCopy, keys[1])));
    }

    [Fact]
    public async Task ASnapshotIdenticalToTheOneBefore_IsNotFiledASecondTime()
    {
        // Measured on 2026-08-12: the schedule is polled every 60 seconds and changed six
        // times that day, so 1,433 of its 1,439 snapshots were a byte-for-byte copy of
        // their predecessor (#57). The Archive records each distinct body and the moment
        // it first appeared; nothing is lost by not filing the copies, because a repeat
        // says only that the poll happened, which the log says too.
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = ScheduleWith((GameId, "In Progress - Top of 3rd", null));
        await using var capture = await CaptureHarness.StartAsync(presto);

        await CaptureHarness.WaitForAsync(
            () => presto.ScheduleRequests.Count >= 4, "several schedule polls");

        var key = Assert.Single(ScheduleKeys(capture));
        Assert.Equal(presto.Schedule, await File.ReadAllBytesAsync(Path.Combine(capture.WorkingCopy, key)));
    }

    [Fact]
    public async Task WhenTheScheduleMovesOn_TheNewBodyIsFiled()
    {
        // The guard on the test above: without it, dedup could be filing nothing at all
        // after the first snapshot of a series and that test would still pass.
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = ScheduleWith((GameId, "In Progress - Top of 3rd", null));
        await using var capture = await CaptureHarness.StartAsync(presto);
        await CaptureHarness.WaitForAsync(
            () => ScheduleKeys(capture).Count == 1, "the first schedule snapshot");

        var moved = ScheduleWith((GameId, "In Progress - Bottom of 3rd", null));
        presto.Schedule = moved;

        await CaptureHarness.WaitForAsync(
            () => ScheduleKeys(capture).Count == 2, "the schedule that moved on");
        Assert.Equal(moved,
            await File.ReadAllBytesAsync(Path.Combine(capture.WorkingCopy, ScheduleKeys(capture)[1])));
    }

    [Fact]
    public async Task ABodyThatComesBackAfterAnother_IsFiledAgain()
    {
        // Comparison is against the immediate predecessor, not against everything ever
        // seen: a game listed as live, then final, then live again is three observations
        // and the Archive has to be able to say when each of them was made. A content set
        // would collapse the third into the first and lose the ordering entirely.
        var top = ScheduleWith((GameId, "In Progress - Top of 3rd", null));
        var bottom = ScheduleWith((GameId, "In Progress - Bottom of 3rd", null));

        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = top;
        await using var capture = await CaptureHarness.StartAsync(presto);
        await CaptureHarness.WaitForAsync(
            () => ScheduleKeys(capture).Count == 1 && presto.ScheduleRequests.Count >= 2,
            "one snapshot from two polls of the same schedule");

        presto.Schedule = bottom;
        await CaptureHarness.WaitForAsync(() => ScheduleKeys(capture).Count == 2, "the second body");

        presto.Schedule = top;
        await CaptureHarness.WaitForAsync(() => ScheduleKeys(capture).Count == 3, "the first body, again");

        var keys = ScheduleKeys(capture);
        Assert.Equal(
            new[] { top, bottom, top },
            await Task.WhenAll(keys.Select(key =>
                File.ReadAllBytesAsync(Path.Combine(capture.WorkingCopy, key)))));
    }

    [Fact]
    public async Task ARestartedCapture_DoesNotRefileTheSnapshotItAlreadyHolds()
    {
        // What a series ends with is held in memory, and capture restarts are ordinary —
        // a deliberate act at a human-chosen hour (ADR-0003), and every container restart.
        // Seeding from the working copy is what keeps a restart from costing one duplicate
        // per series each time.
        var workingCopy = Directory.CreateTempSubdirectory("wpbl-restart-").FullName;
        try
        {
            await using var presto = await FakePresto.StartAsync();
            presto.Schedule = ScheduleWith((GameId, "In Progress - Top of 3rd", null));

            await using (var first = await CaptureHarness.StartAsync(presto, workingCopy: workingCopy))
            {
                await CaptureHarness.WaitForAsync(
                    () => ScheduleKeys(first).Count == 1, "the first capture's snapshot");
            }

            var polledBefore = presto.ScheduleRequests.Count;
            await using var second = await CaptureHarness.StartAsync(presto, workingCopy: workingCopy);

            await CaptureHarness.WaitForAsync(
                () => presto.ScheduleRequests.Count >= polledBefore + 3, "polls after the restart");
            Assert.Single(ScheduleKeys(second));
        }
        finally
        {
            Directory.Delete(workingCopy, recursive: true);
        }
    }

    [Fact]
    public async Task TheCompleteTrackingList_IsArchivedFromTheEndpointTheGameCentreNeverCalls()
    {
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        presto.ActivityPagesFor(GameId).Add(await FixtureBytesAsync(ActivityFixture));
        await using var capture = await CaptureHarness.StartAsync(presto);

        // `boxscore.tracking_activity` is capped at the newest 200; this endpoint serves the
        // whole game and is the only place that does (#85). It lands byte for byte, under a
        // prefix of its own, with the offset in the key so a paged list files in order.
        Assert.Equal(presto.Activities[GameId][0],
            await CaptureHarness.WaitForObjectAsync(capture.WorkingCopy, $"rest/activity/{GameId}/"));
        Assert.EndsWith("-000000.json", Assert.Single(ActivityKeys(capture, GameId)));

        var request = Assert.Single(presto.ActivityRequests.Distinct());
        Assert.Equal((GameId, "1000", "0"), request);
    }

    [Fact]
    public async Task ATrackingListLongerThanOnePage_IsArchivedWhole()
    {
        // The largest game seen is 384 activities, so a full page has never happened. The
        // parameter is real, though, and a list that outgrows one request must not be
        // archived as its first thousand — that is the boxscore cap all over again.
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        presto.ActivityPagesFor(GameId).Add(ActivityPage(1000));
        presto.ActivityPagesFor(GameId).Add(ActivityPage(7));
        await using var capture = await CaptureHarness.StartAsync(presto);

        await CaptureHarness.WaitForAsync(
            () => ActivityKeys(capture, GameId).Count >= 2, "both pages of the tracking list");

        // A short page ends the pass: the second page is asked for because the first was
        // full, and no third is asked for because the second was not.
        var offsets = presto.ActivityRequests.Where(r => r.GameId == GameId).Select(r => r.Offset).Distinct();
        Assert.Equal(["0", "1000"], offsets.Order(StringComparer.Ordinal));

        // Both pages of one pass share a stamp and differ only by offset, so they sort into
        // the order they were served.
        var keys = ActivityKeys(capture, GameId).Take(2).ToList();
        Assert.EndsWith("-000000.json", keys[0]);
        Assert.EndsWith("-001000.json", keys[1]);
        Assert.Equal(
            keys[0][..keys[0].LastIndexOf('-')],
            keys[1][..keys[1].LastIndexOf('-')]);
    }

    [Fact]
    public async Task APageOfATrackingList_IsComparedAgainstThatPage_NotThePageBeforeIt()
    {
        // Every page of every pass files into one directory, so "the snapshot before this
        // one" there is the previous *page* unless the offset is part of what makes a
        // series. It has to be: a provider that ignored `offset` and served page one twice
        // — the case MaxTrackingPages exists for — would otherwise have its second page
        // dropped as a repeat, leaving a pass with `-000000` present and `-001000` missing.
        // A hole in a paged set is a worse thing to leave behind than a duplicate.
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        var page = ActivityPage(1000);
        presto.ActivityPagesFor(GameId).Add(page);
        presto.ActivityPagesFor(GameId).Add(page);
        presto.ActivityPagesFor(GameId).Add(ActivityPage(3));
        await using var capture = await CaptureHarness.StartAsync(presto);

        await CaptureHarness.WaitForAsync(
            () => ActivityKeys(capture, GameId).Count >= 3, "all three pages of the first pass");

        var keys = ActivityKeys(capture, GameId).Take(3).ToList();
        Assert.EndsWith("-000000.json", keys[0]);
        Assert.EndsWith("-001000.json", keys[1]);
        Assert.EndsWith("-002000.json", keys[2]);
        Assert.Equal(page, await File.ReadAllBytesAsync(Path.Combine(capture.WorkingCopy, keys[1])));
    }

    [Fact]
    public async Task AGameWithNoTrackingYet_IsArchivedAsTheEmptyListItIs()
    {
        // Six of the eight finals played so far serve zero activities, and tracking arrives
        // days late per game — so "no tracking" is a dated observation worth filing, not an
        // absence to skip. Deciding otherwise would mean capture reading the body it is
        // meant to be archiving unread.
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        await using var capture = await CaptureHarness.StartAsync(presto);

        Assert.Equal("""{"activity":[],"count":0}"""u8.ToArray(),
            await CaptureHarness.WaitForObjectAsync(capture.WorkingCopy, $"rest/activity/{GameId}/"));
    }

    [Fact]
    public async Task ATrackingSnapshotThatFails_CostsNeitherTheBoxscoreNorTheSocket()
    {
        var frames = await FakePresto.RecordedFramesAsync(FramesFixture);
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        presto.Boxscores[GameId] = await FixtureBytesAsync(BoxscoreFixture);
        presto.Sessions.Add(new PrestoSession(frames));
        // An error body is not a tracking list. It is not archived either — under this
        // prefix it would be a page ingest fails on every cycle from now on.
        presto.ActivityStatus = 503;
        await using var capture = await CaptureHarness.StartAsync(presto);

        Assert.Equal(presto.Boxscores[GameId],
            await CaptureHarness.WaitForObjectAsync(capture.WorkingCopy, $"rest/boxscore/{GameId}/"));
        await CaptureHarness.WaitForAsync(
            () => ArchivedFrames(capture).Count == frames.Count, "every frame");
        Assert.Empty(ActivityKeys(capture, GameId));
    }

    [Fact]
    public async Task TheStandingsTable_IsArchivedForEverySeasonTheScheduleNames()
    {
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        presto.Standings[SeasonId] = await FixtureBytesAsync(StandingsFixture);
        await using var capture = await CaptureHarness.StartAsync(presto);

        // Which season to ask about is read out of the schedule capture already polls, so
        // nothing configures it — and the table lands byte for byte like every other
        // response, under a key of its own season.
        Assert.Equal(presto.Standings[SeasonId],
            await CaptureHarness.WaitForObjectAsync(capture.WorkingCopy, $"rest/standings/{SeasonId}/"));
    }

    [Fact]
    public async Task WebsocketFrames_AreArchivedExactlyAsReceived()
    {
        var frames = await FakePresto.RecordedFramesAsync(FramesFixture);
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        presto.Sessions.Add(new PrestoSession(frames));
        await using var capture = await CaptureHarness.StartAsync(presto);

        await CaptureHarness.WaitForAsync(
            () => ArchivedFrames(capture).Count == frames.Count, $"{frames.Count} archived frames");

        // Including the 83 KB boxscore delta, which arrives in many parts and must be
        // reassembled whole rather than truncated at a buffer boundary.
        Assert.Equal(
            frames.Select(frame => Encoding.UTF8.GetString(frame.Payload)),
            ArchivedFrames(capture));
        Assert.Equal($"game:{GameId},boxscore:{GameId}", Assert.Single(presto.Subscriptions));
    }

    [Fact]
    public async Task ABinaryFrame_IsArchivedAsRecoverableBytes()
    {
        // Never observed on this feed. Capture-first means recording one anyway rather
        // than deciding in advance that it cannot happen.
        byte[] payload = [0x00, 0x01, 0xFE, 0xFF];
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        presto.Sessions.Add(new PrestoSession([new PrestoFrame(payload, Binary: true)]));
        await using var capture = await CaptureHarness.StartAsync(presto);

        await CaptureHarness.WaitForAsync(
            () => Envelopes(capture).Any(e => e.Kind == "frame"), "a binary frame");

        var frame = Envelopes(capture).First(e => e.Kind == "frame");
        Assert.True(frame.Element.GetProperty("binary").GetBoolean());
        Assert.Equal(payload, Convert.FromHexString(frame.Element.GetProperty("raw").GetString()!));
    }

    [Fact]
    public async Task ADroppedSocket_Resubscribes_AndLeavesTheGapVisibleInTheArchive()
    {
        var frames = await FakePresto.RecordedFramesAsync(FramesFixture);
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        // The first connection is dropped without a close handshake, mid-game; the second
        // carries the rest. The drop waits for a signal rather than following the second
        // frame immediately: an abort discards whatever the client has not yet read, so
        // an unsignalled drop is a race the client only wins when a core is free.
        var recordedTheFirstFrames = new TaskCompletionSource();
        presto.Sessions.Add(new PrestoSession(
            frames.Take(2).ToList(), Drop: true, DropWhen: recordedTheFirstFrames.Task));
        presto.Sessions.Add(new PrestoSession(frames.Skip(2).ToList()));
        await using var capture = await CaptureHarness.StartAsync(presto);

        await CaptureHarness.WaitForAsync(
            () => ArchivedFrames(capture).Count == 2, "the frames from before the drop");
        recordedTheFirstFrames.SetResult();

        await CaptureHarness.WaitForAsync(
            () => ArchivedFrames(capture).Count == frames.Count, "every frame across the reconnect");

        // The gap is a line in the Archive, not something a reader has to infer: the drop
        // is recorded where it happened, between the frames either side of it.
        var events = Envelopes(capture)
            .Select(e => e.Kind == "connection" ? e.Element.GetProperty("event").GetString()! : "frame")
            .ToList();
        Assert.Equal(["open", "frame", "frame", "error", "open", "frame", "frame", "frame", "frame"], events);
        Assert.Contains("WebSocket", Envelopes(capture)
            .First(e => e.Kind == "connection" && e.Element.GetProperty("event").GetString() == "error")
            .Element.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task AWedgedSocket_IsTreatedAsDead_AndTheGapIsVisibleInTheArchive()
    {
        // The failure the dead-man's switch cannot see (#44): the socket is open, cycles
        // complete, the switch pings, and no frames are arriving. Silence on a game
        // capture believes is live is treated as a dead socket and reconnected — the same
        // path a dropped one takes, recorded the same way.
        var frames = await FakePresto.RecordedFramesAsync(FramesFixture);
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        presto.Sessions.Add(new PrestoSession([]));
        presto.Sessions.Add(new PrestoSession(frames));
        await using var capture = await CaptureHarness.StartAsync(
            presto, settings => settings["Capture:SilenceSeconds"] = "0.5");

        await CaptureHarness.WaitForAsync(
            () => ArchivedFrames(capture).Count == frames.Count, "every frame after the wedge was cleared");

        var events = Envelopes(capture)
            .Select(e => e.Kind == "connection" ? e.Element.GetProperty("event").GetString()! : "frame")
            .ToList();
        Assert.Equal("open", events[0]);
        // Stated, not inferred: the reason the socket was thrown away is in the Archive.
        Assert.Equal("error", events[1]);
        Assert.Equal("open", events[2]);
        Assert.Contains("silent", Envelopes(capture)
            .First(e => e.Kind == "connection" && e.Element.GetProperty("event").GetString() == "error")
            .Element.GetProperty("detail").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ASocketThatIsMerelyQuiet_IsNotReconnectedForever()
    {
        // The other side of the trade: `IntentFor` can believe a finished game is
        // live (api-recon quirk 16), and a game that will never send another frame must
        // not be reconnected in a loop for as long as capture runs. After a few silent
        // reconnects the evidence says quiet, not wedged, and capture stops throwing the
        // socket away.
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        await using var capture = await CaptureHarness.StartAsync(presto, settings =>
        {
            settings["Capture:SilenceSeconds"] = "0.2";
            settings["Capture:MaxSilentReconnects"] = "2";
        });

        await CaptureHarness.WaitForAsync(() => presto.Connections == 3, "the bounded reconnects");

        // Long enough for several more timeouts, had the bound not held.
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.Equal(3, presto.Connections);
    }

    [Fact]
    public async Task AFrameAfterAQuietStretch_BuysBackTheReconnectBound()
    {
        // Capture connects 45 minutes before first pitch, so a game's *normal* opening is
        // a long silence: spend the bound there and never re-arm it, and the wedge this
        // whole mechanism exists for would go undetected for the rest of the game. A
        // frame is the evidence the socket is alive, so it restores the watch.
        var frames = await FakePresto.RecordedFramesAsync(FramesFixture);
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        presto.Sessions.Add(new PrestoSession([]));                 // silence: spends the bound
        presto.Sessions.Add(new PrestoSession(frames.Take(1).ToList()));  // one frame, then quiet again
        presto.Sessions.Add(new PrestoSession(frames.Skip(1).ToList()));  // the reconnect the frame bought
        await using var capture = await CaptureHarness.StartAsync(presto, settings =>
        {
            settings["Capture:SilenceSeconds"] = "0.3";
            settings["Capture:MaxSilentReconnects"] = "1";
        });

        await CaptureHarness.WaitForAsync(
            () => ArchivedFrames(capture).Count == frames.Count,
            "the frames from the connection the bound was bought back for");
    }

    [Fact]
    public async Task TheWorkingCopy_SyncsIntoTheBucketThroughTheArchiveStore()
    {
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        presto.Boxscores[GameId] = await FixtureBytesAsync(BoxscoreFixture);
        await using var capture = await CaptureHarness.StartAsync(presto);

        // Same keys, same bytes: the bucket is the canonical Archive and disk is the
        // working copy, so a key that reached the bucket is a snapshot that survives the
        // droplet.
        Assert.Equal(presto.Schedule,
            await CaptureHarness.WaitForObjectAsync(capture.Bucket, "rest/games/"));
        Assert.Equal(presto.Boxscores[GameId],
            await CaptureHarness.WaitForObjectAsync(capture.Bucket, $"rest/boxscore/{GameId}/"));
    }

    [Fact]
    public async Task WhenTheBucketRejectsAWrite_LocalFilesSurvive_AndALaterCycleSyncsThem()
    {
        var failing = new FailingArchiveWriter();
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        await using var capture = await CaptureHarness.StartAsync(
            presto,
            settings => settings["Capture:HeartbeatUrl"] = presto.HeartbeatUrl,
            services => services.AddSingleton<IArchiveWriter>(failing));
        failing.Inner = new FilesystemArchiveStore(capture.Bucket);

        // While the bucket is unreachable, capture keeps recording: the local snapshot is
        // there, and nothing has been dropped to make room for a failed upload.
        await CaptureHarness.WaitForAsync(() => failing.Failures > 0, "a failed sync");
        var archived = await CaptureHarness.WaitForObjectAsync(capture.WorkingCopy, "rest/games/");
        Assert.Equal(presto.Schedule, archived);
        Assert.Empty(CaptureHarness.Keys(capture.Bucket));

        // The switch goes quiet the moment syncing starts failing, and stays quiet: a
        // cycle that could not sync has not done its job, and that is what the switch
        // exists to notice. (Quiet cycles with nothing to sync still report in — see
        // EverySuccessfulSyncCycle_PingsTheDeadMansSwitch — so this is the failure
        // speaking, not an unconfigured URL.)
        var pings = presto.Pings.Count;
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.True(failing.Failures > 1, "the sync kept trying");
        Assert.Equal(pings, presto.Pings.Count);

        // Nothing had to be replayed by hand — the next cycle picks the file up again,
        // and reports in once it has.
        failing.Healthy = true;
        Assert.Equal(presto.Schedule, await CaptureHarness.WaitForObjectAsync(capture.Bucket, "rest/games/"));
        await CaptureHarness.WaitForAsync(() => !presto.Pings.IsEmpty, "the switch reporting in again");
    }

    [Fact]
    public async Task EverySuccessfulSyncCycle_PingsTheDeadMansSwitch()
    {
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        await using var capture = await CaptureHarness.StartAsync(
            presto, settings => settings["Capture:HeartbeatUrl"] = presto.HeartbeatUrl);

        // Silence is the alert, so the ping has to be repeated and unconditional — a
        // quiet night with nothing to sync still reports in.
        await CaptureHarness.WaitForAsync(() => presto.Pings.Count >= 3, "repeated heartbeat pings");
    }

    [Fact]
    public async Task WhenTheWorkingCopyCannotBeWrittenTo_TheSwitchGoesQuiet()
    {
        // File modes are how this test takes the disk away, so it has nothing to say when
        // the process can ignore them. (xunit 2.x has no runtime skip.)
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
            return;

        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        await using var capture = await CaptureHarness.StartAsync(
            presto, settings => settings["Capture:HeartbeatUrl"] = presto.HeartbeatUrl);
        await CaptureHarness.WaitForAsync(() => !presto.Pings.IsEmpty, "the switch reporting in");

        // A full disk looks like this from the inside: what arrives can no longer be
        // written down, which is the one thing capture exists to do. Syncing keeps
        // succeeding — there is simply nothing new to sync — so a switch that watched
        // only the bucket would report a healthy capture recording nothing.
        //
        // Every directory, not just the schedule's: a full disk fails every write, and
        // capture has more than one writer per cycle. A one-directory version of this test
        // would leave the other writers succeeding, and it is the *latch* rather than this
        // test that now catches that (#86) — see
        // AWriteFailureLatchesTheWorkingCopyUnhealthy_EvenAfterAnotherWriterSucceeds.
        var locked = Directories(capture.WorkingCopy);
        foreach (var directory in locked)
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            await WaitUntilQuietAsync(presto);
        }
        finally
        {
            foreach (var directory in locked)
                File.SetUnixFileMode(directory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        // Giving the disk back does not bring the switch back (#86). Capture is writing
        // again — the writable probe proves it, since a schedule that has not changed is
        // skipped rather than filed — and the switch stays silent regardless, because a
        // capture that dropped something has dropped it whatever the disk does afterwards.
        // Only a restart clears that, which is a human noticing, which is the point.
        var pings = presto.Pings.Count;
        var probe = new FileInfo(Path.Combine(capture.WorkingCopy, ".capture-writable"));
        var wedgedAt = probe.LastWriteTimeUtc;
        await CaptureHarness.WaitForAsync(
            () => { probe.Refresh(); return probe.LastWriteTimeUtc > wedgedAt; },
            "capture writing to disk again");
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.Equal(pings, presto.Pings.Count);
    }

    [Fact]
    public async Task AWriteFailureLatchesTheWorkingCopyUnhealthy_EvenAfterAnotherWriterSucceeds()
    {
        // The gap #86 was opened for, deterministically rather than by racing capture's
        // writers against each other: a *partial* failure — one prefix unwritable, one
        // game's frame log wedged — used to be masked by the next writer to succeed,
        // because the flag meant "the most recent write worked" while the dead-man's
        // switch read it as "capture is recording what it should".
        var root = Directory.CreateTempSubdirectory("wpbl-latch-").FullName;
        try
        {
            using var workingCopy = new WorkingCopy(root);
            Assert.True(workingCopy.Healthy);

            // A file where a directory has to go: a write failure confined to one prefix,
            // with no file modes involved, so this holds on any OS and as any user.
            File.WriteAllText(Path.Combine(root, "rest"), "not a directory");
            await Assert.ThrowsAnyAsync<IOException>(() => workingCopy.WriteSnapshotAsync(
                "rest/games/20260815T000000.000000Z.json", "[]"u8.ToArray(), CancellationToken.None));
            Assert.False(workingCopy.Healthy);

            // Every other writer carries on succeeding — and none of them may report the
            // capture healthy again. The latch holds for the life of the process.
            Assert.True(await workingCopy.WriteSnapshotAsync(
                "wp/players/20260815T000000.000000Z-p01.json", "[]"u8.ToArray(), CancellationToken.None));
            workingCopy.AppendFrameLine(GameId, DateTimeOffset.UtcNow, "{}");

            Assert.False(workingCopy.Healthy);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A working copy's directories, deepest first, so restoring modes in the
    /// reverse order never has to write through a directory that is still read-only.</summary>
    private static IReadOnlyList<string> Directories(string root) =>
        [.. Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
            .Append(root)
            .OrderByDescending(path => path.Count(c => c == Path.DirectorySeparatorChar))];

    [Fact]
    public async Task ASecondCaptureAgainstTheSameWorkingCopy_RefusesToStart()
    {
        // Two captures would subscribe to the same channels and both write every frame,
        // silently doubling the Archive.
        await using var presto = await FakePresto.StartAsync();
        await using var first = await CaptureHarness.StartAsync(presto);
        await using var second = CaptureHarness.Build(presto, workingCopy: first.WorkingCopy);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(second.StartAsync);

        Assert.Contains(first.WorkingCopy, ex.Message);
    }

    [Fact]
    public async Task CaptureAll_TakesGamesTheStatusFilterWouldSkip()
    {
        // The point of the flag (#45): the port and capture.py disagree about *which*
        // games to capture (api-recon quirk 16), so comparing what they record means
        // taking selection out of the comparison first. A game finished months ago is
        // the clearest case of one the filter would never pick.
        const string FinishedGame = "long-finished-game";
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = ScheduleWith(
            (GameId, "In Progress - Top of 3rd", null),
            (FinishedGame, "Final", "2026-01-04T02:00:00Z"));
        presto.Boxscores[GameId] = await FixtureBytesAsync(BoxscoreFixture);
        presto.Boxscores[FinishedGame] = await FixtureBytesAsync(BoxscoreFixture);

        await using var capture = await CaptureHarness.StartAsync(
            presto, settings => settings["Capture:CaptureAll"] = "true");

        Assert.Equal(presto.Boxscores[FinishedGame],
            await CaptureHarness.WaitForObjectAsync(capture.WorkingCopy, $"rest/boxscore/{FinishedGame}/"));
    }

    [Fact]
    public async Task WithoutCaptureAll_TheStatusFilterStillDecides()
    {
        // The guard on the test above: without it, that test passes whether the flag
        // works or because nothing filters anything.
        const string FinishedGame = "long-finished-game";
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = ScheduleWith(
            (GameId, "In Progress - Top of 3rd", null),
            (FinishedGame, "Final", "2026-01-04T02:00:00Z"));
        presto.Boxscores[GameId] = await FixtureBytesAsync(BoxscoreFixture);
        presto.Boxscores[FinishedGame] = await FixtureBytesAsync(BoxscoreFixture);

        await using var capture = await CaptureHarness.StartAsync(presto);

        // Wait for the live game, so the absence below is a decision capture has had
        // every opportunity to make rather than a race with startup.
        await CaptureHarness.WaitForObjectAsync(capture.WorkingCopy, $"rest/boxscore/{GameId}/");
        Assert.False(Directory.Exists(
            Path.Combine(capture.WorkingCopy, "rest", "boxscore", FinishedGame)));
    }

    [Fact]
    public async Task AGameFinalDaysAgo_IsStillWatched_ForTheReconciliationBurst()
    {
        // TrackMan reconciles days after finality, so a socket that closed at finality
        // hears none of it (#68). The frame stream was believed to be the only uncapped copy
        // when that was written; `/v1/games/<id>/activity` has since disproved it, which
        // leaves the socket a *faster* copy rather than the only one — still worth holding
        // open, no longer the last line of defence (docs/api-recon.md § TrackMan).
        const string TrackedGame = "reconciling-game";
        var burst = await FakePresto.RecordedFramesAsync(FramesFixture);
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = ScheduleWith(
            (TrackedGame, "Final", DateTimeOffset.UtcNow.AddDays(-2).ToString("O")));
        presto.Boxscores[TrackedGame] = await FixtureBytesAsync(BoxscoreFixture);
        presto.Sessions.Add(new PrestoSession(burst));

        await using var capture = await CaptureHarness.StartAsync(presto);

        await CaptureHarness.WaitForAsync(
            () => ArchivedFrames(capture, TrackedGame).Count == burst.Count,
            "the reconciliation frames of a game that is long final");

        // And the capped list is taken too, on a slow cadence: belt and braces for a
        // burst that fires while the socket happens to be reconnecting.
        Assert.Equal(presto.Boxscores[TrackedGame],
            await CaptureHarness.WaitForObjectAsync(capture.WorkingCopy, $"rest/boxscore/{TrackedGame}/"));
    }

    [Fact]
    public async Task AWatchedGame_IsSnapshottedOnTheSlowCadence_NotALiveGames()
    {
        // The two cadences are the point of the watch's REST half: nothing about a
        // finished game changes any more, so the same bytes fetched every two minutes for
        // five days are the same bytes. Without this, the branch could be deleted and
        // every other test would still pass.
        const string WatchedGame = "watched-game";
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = ScheduleWith(
            (WatchedGame, "Final", DateTimeOffset.UtcNow.AddDays(-2).ToString("O")));
        presto.Boxscores[WatchedGame] = await FixtureBytesAsync(BoxscoreFixture);

        await using var capture = await CaptureHarness.StartAsync(presto, settings =>
        {
            settings["Capture:SnapshotSeconds"] = "0.1";
            settings["Capture:ReconciliationSnapshotSeconds"] = "60";
        });

        await CaptureHarness.WaitForObjectAsync(capture.WorkingCopy, $"rest/boxscore/{WatchedGame}/");

        // Long enough for a live game's cadence to have taken a dozen more.
        await Task.Delay(TimeSpan.FromSeconds(1.5));

        // Counted at the provider, not in the Archive: a finished game serves the same
        // bytes every time, so since #57 the Archive holds one object either way and
        // counting objects here would pass whatever the cadence did.
        Assert.Single(presto.BoxscoreRequests, gameId => gameId == WatchedGame);
    }

    [Fact]
    public async Task WhenAGameSettlesIntoBeingFinal_TheWatchTakesOverFromLiveCapture()
    {
        // The handover is a stop and a start, not a flag: the game was being captured as
        // live, the schedule then says it finished days ago, and capture keeps listening —
        // on a watch's footing — rather than letting the game go.
        const string SettlingGame = "settling-game";
        var burst = await FakePresto.RecordedFramesAsync(FramesFixture);
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = ScheduleWith((SettlingGame, "In Progress - Top of 3rd", null));
        presto.Boxscores[SettlingGame] = await FixtureBytesAsync(BoxscoreFixture);
        presto.Sessions.Add(new PrestoSession([]));     // the live capture, quiet
        presto.Sessions.Add(new PrestoSession(burst));  // what the watch is there for
        await using var capture = await CaptureHarness.StartAsync(presto);
        await CaptureHarness.WaitForAsync(() => presto.Connections == 1, "the live capture");

        presto.Schedule = ScheduleWith(
            (SettlingGame, "Final", DateTimeOffset.UtcNow.AddDays(-2).ToString("O")));

        await CaptureHarness.WaitForAsync(
            () => ArchivedFrames(capture, SettlingGame).Count == burst.Count,
            "the burst, on the connection the watch made");
    }

    /// <summary>A page of the schedule holding <paramref name="count"/> entries numbered
    /// from <paramref name="from"/>: enough of the envelope to page on, and no more.</summary>
    private static byte[] SchedulePage(int from, int count) =>
        ScheduleWith([.. Enumerable.Range(from, count)
            .Select(entry => ($"g{entry:D4}", "Not Started", (string?)null))]);

    private static byte[] ScheduleWith(params (string GameId, string Status, string? CompletedAt)[] games) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            games = games.Select(game => new
            {
                game_id = game.GameId,
                status = game.Status,
                scheduled_start = "2026-08-02T23:30:00Z",
                completed_at = game.CompletedAt,
            }),
        });

    [Fact]
    public async Task ThePlayerDirectory_IsArchivedPageByPage_ExactlyAsServed()
    {
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        presto.PlayerDirectoryPages.Add(await FixtureBytesAsync(DirectoryFixture));
        presto.PlayerDirectoryPages.Add("""[]"""u8.ToArray());
        await using var capture = await CaptureHarness.StartAsync(presto);

        // Both pages, under one capture stamp, zero-padded so page order is key order.
        await CaptureHarness.WaitForAsync(
            () => DirectoryKeys(capture).Count == 2, "both directory pages archived");
        var keys = DirectoryKeys(capture);
        Assert.EndsWith("-p01.json", keys[0], StringComparison.Ordinal);
        Assert.EndsWith("-p02.json", keys[1], StringComparison.Ordinal);
        Assert.Equal(keys[0][..^"-p01.json".Length], keys[1][..^"-p02.json".Length]);
        Assert.Equal(presto.PlayerDirectoryPages[0],
            await File.ReadAllBytesAsync(Path.Combine(capture.WorkingCopy, keys[0])));
    }

    [Fact]
    public async Task ThePlayerDirectoryFetch_IdentifiesTheProjectHonestly()
    {
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        presto.PlayerDirectoryPages.Add("""[]"""u8.ToArray());
        await using var capture = await CaptureHarness.StartAsync(presto);

        await CaptureHarness.WaitForAsync(
            () => !presto.LeagueRequests.IsEmpty, "a league site request");

        // Their robots.txt allows generic agents and names AI crawlers to disallow them;
        // ours must be neither one of those nor a browser wearing a disguise.
        Assert.True(presto.LeagueRequests.TryDequeue(out var request));
        var userAgent = request.UserAgent;
        Assert.Contains("wpbl-stats", userAgent, StringComparison.Ordinal);
        Assert.Contains("github.com/Kombuchelada/wpbl-stats", userAgent, StringComparison.Ordinal);
        Assert.DoesNotContain("Mozilla", userAgent, StringComparison.OrdinalIgnoreCase);
        foreach (var crawler in new[] { "ClaudeBot", "GPTBot", "CCBot", "bot/", "spider", "crawler" })
            Assert.DoesNotContain(crawler, userAgent, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TheGameVenueAndTeamRecords_AreArchivedUnderTheirOwnPrefixes()
    {
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        presto.PagesFor("wpbl_game").Add(await FixtureBytesAsync(GamesFixture));
        presto.PagesFor("wpbl_venue").Add(await FixtureBytesAsync(VenuesFixture));
        presto.PagesFor("wpbl_team").Add(await FixtureBytesAsync(TeamsFixture));
        await using var capture = await CaptureHarness.StartAsync(presto);

        foreach (var (prefix, served) in new[]
                 {
                     ("wp/games/", presto.PagesFor("wpbl_game")[0]),
                     ("wp/venues/", presto.PagesFor("wpbl_venue")[0]),
                     ("wp/teams/", presto.PagesFor("wpbl_team")[0]),
                 })
        {
            var body = await CaptureHarness.WaitForObjectAsync(capture.WorkingCopy, prefix);
            Assert.Equal(served, body);
        }
    }

    [Fact]
    public async Task TheGameTypeTaxonomy_IsArchivedBesideThePostTypes_UnderTheSameCycleStamp()
    {
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        presto.PagesFor("wpbl_player").Add(await FixtureBytesAsync(DirectoryFixture));
        presto.PagesFor("wpbl_venue").Add(await FixtureBytesAsync(VenuesFixture));
        presto.PagesFor("wpbl_team").Add(await FixtureBytesAsync(TeamsFixture));
        presto.PagesFor("wpbl_game").Add(await FixtureBytesAsync(GamesFixture));
        presto.PagesFor("game_type").Add(await FixtureBytesAsync(GameTypesFixture));
        await using var capture = await CaptureHarness.StartAsync(presto);

        // The taxonomy is the only machine-readable source of the words "Championship
        // Game 3", and the postseason it describes runs from the ninth to the
        // twenty-second: what is not recorded in that window is gone, and nothing reads
        // these terms yet (ADR-0012, issue #208). So the assertion is capture's whole
        // contract and nothing beyond it — the bytes the league served are the bytes on
        // disk, under a key shaped like the four collections it was added beside.
        var served = new (string Prefix, byte[] Body)[]
        {
            ("wp/players/", presto.PagesFor("wpbl_player")[0]),
            ("wp/venues/", presto.PagesFor("wpbl_venue")[0]),
            ("wp/teams/", presto.PagesFor("wpbl_team")[0]),
            ("wp/games/", presto.PagesFor("wpbl_game")[0]),
            ("wp/game-types/", presto.PagesFor("game_type")[0]),
        };
        foreach (var (prefix, body) in served)
            Assert.Equal(body, await CaptureHarness.WaitForObjectAsync(capture.WorkingCopy, prefix));

        // And it is part of the day's cycle rather than a fifth thing on its own clock:
        // one stamp covers all five, which is what makes a day's capture a day's capture
        // however the key listing sorts them. Comparing the earliest key under each
        // prefix is what keeps this honest while the harness's wound-down interval runs
        // several cycles inside the test.
        Assert.Single(served.Select(entry => FirstStamp(capture, entry.Prefix)).Distinct(StringComparer.Ordinal));
    }

    /// <summary>The capture stamp on the earliest-archived page under a prefix.</summary>
    private static string FirstStamp(CaptureHarness capture, string prefix)
    {
        var key = CaptureHarness.Keys(capture.WorkingCopy)
            .First(candidate => candidate.StartsWith(prefix, StringComparison.Ordinal));
        return key[prefix.Length..key.LastIndexOf("-p", StringComparison.Ordinal)];
    }

    [Fact]
    public async Task OneCollectionFailing_DoesNotCostTheOthersTheirCapture()
    {
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        // The player directory 404s — no pages configured — while the venue collection is
        // served. They are five independent collections sharing a host, so one going away
        // must not take the other four with it (#76).
        presto.PagesFor("wpbl_venue").Add(await FixtureBytesAsync(VenuesFixture));
        await using var capture = await CaptureHarness.StartAsync(presto);

        Assert.Equal(
            presto.PagesFor("wpbl_venue")[0],
            await CaptureHarness.WaitForObjectAsync(capture.WorkingCopy, "wp/venues/"));
        Assert.Empty(DirectoryKeys(capture));
    }

    [Fact]
    public async Task ADirectoryFetchThatFails_ArchivesNothingAndLeavesGameCaptureRunning()
    {
        await using var presto = await FakePresto.StartAsync();
        presto.Schedule = await FixtureBytesAsync(ScheduleFixture);
        presto.Boxscores[GameId] = await FixtureBytesAsync(BoxscoreFixture);
        // No pages configured: every request 404s, which is what a shape change or a
        // referer block looks like from here.
        await using var capture = await CaptureHarness.StartAsync(presto);

        // Stats capture is untouched by it — the whole point of the separate cadence.
        Assert.Equal(presto.Schedule,
            await CaptureHarness.WaitForObjectAsync(capture.WorkingCopy, "rest/games/"));
        Assert.Empty(DirectoryKeys(capture));
    }

    [Fact]
    public void AHalfWrittenSnapshot_IsNotAnArchivedObject()
    {
        // Pins the rule the test above depends on, deterministically rather than by
        // racing for it: snapshots are written write-then-rename, and a test that counts
        // a `.part` as arrived passes on a fast disk and fails on a CI runner. That
        // happened, in run 31041...; this is what stops it happening twice.
        var root = Directory.CreateTempSubdirectory("wpbl-keys-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "wp", "players"));
            File.WriteAllText(Path.Combine(root, "wp", "players", "20260805T000000.000000Z-p01.json"), "[]");
            File.WriteAllText(Path.Combine(root, "wp", "players", "20260805T000000.000000Z-p02.json.part"), "[");

            Assert.Equal(["wp/players/20260805T000000.000000Z-p01.json"], CaptureHarness.Keys(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A tracking page of <paramref name="count"/> activities, shaped like the
    /// provider's envelope and no more: what is under test here is paging, not fields.</summary>
    private static byte[] ActivityPage(int count) =>
        Encoding.UTF8.GetBytes(
            $$"""{"activity":[{{string.Join(',', Enumerable.Range(0, count)
                .Select(i => $$"""{"activity_id":"s:{{i}}"}"""))}}],"count":{{count}}}""");

    private static IReadOnlyList<string> ActivityKeys(CaptureHarness capture, string gameId) =>
        [.. CaptureHarness.Keys(capture.WorkingCopy)
            .Where(key => key.StartsWith($"rest/activity/{gameId}/", StringComparison.Ordinal))];

    private static IReadOnlyList<string> ScheduleKeys(CaptureHarness capture) =>
        [.. CaptureHarness.Keys(capture.WorkingCopy)
            .Where(key => key.StartsWith("rest/games/", StringComparison.Ordinal))];

    private static IReadOnlyList<string> BoxscoreKeys(CaptureHarness capture, string gameId) =>
        [.. CaptureHarness.Keys(capture.WorkingCopy)
            .Where(key => key.StartsWith($"rest/boxscore/{gameId}/", StringComparison.Ordinal))];

    private static IReadOnlyList<string> DirectoryKeys(CaptureHarness capture) =>
        [.. CaptureHarness.Keys(capture.WorkingCopy)
            .Where(key => key.StartsWith("wp/players/", StringComparison.Ordinal))];

    /// <summary>Waits until the dead-man's switch has stopped reporting in.</summary>
    private static async Task WaitUntilQuietAsync(FakePresto presto)
    {
        // Long enough to cover several sync cycles at the harness's intervals: silence
        // has to be sustained to mean anything.
        var quietFor = TimeSpan.FromSeconds(1);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var pings = presto.Pings.Count;
            await Task.Delay(quietFor);
            if (presto.Pings.Count == pings)
                return;

            Assert.True(DateTime.UtcNow < deadline, "The switch never went quiet");
        }
    }

    private static Task<byte[]> FixtureBytesAsync(string fixtureFileName) =>
        File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureFileName));

    private sealed record Envelope(string Kind, JsonElement Element);

    private static IReadOnlyList<Envelope> Envelopes(CaptureHarness capture, string gameId = GameId) =>
        [.. capture.FrameLog(gameId)
            .Select(line => JsonDocument.Parse(line).RootElement)
            .Select(element => new Envelope(element.GetProperty("kind").GetString()!, element))];

    /// <summary>The frame text as archived — what a reader gets back out of the Archive.</summary>
    private static IReadOnlyList<string> ArchivedFrames(CaptureHarness capture, string gameId = GameId) =>
        [.. Envelopes(capture, gameId)
            .Where(e => e.Kind == "frame")
            .Select(e => e.Element.GetProperty("raw").GetString()!)];

    /// <summary>A bucket that is having a bad day, and then isn't.</summary>
    private sealed class FailingArchiveWriter : IArchiveWriter
    {
        private int _failures;

        public IArchiveWriter? Inner { get; set; }

        public bool Healthy { get; set; }

        public int Failures => Volatile.Read(ref _failures);

        public Task WriteAsync(string key, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
        {
            if (Healthy && Inner is not null)
                return Inner.WriteAsync(key, content, cancellationToken);

            Interlocked.Increment(ref _failures);
            throw new HttpRequestException("the bucket is unreachable");
        }
    }
}
