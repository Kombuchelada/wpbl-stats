using WpblStats.Capture;

namespace WpblStats.Tests;

/// <summary>
/// Which games capture holds a socket open for, read off a real archived schedule
/// (issue #40). The rules are capture.py's, with one deliberate difference recorded
/// below; the clock is a parameter so a test asserts the rule rather than the day it ran.
/// </summary>
public sealed class ScheduleSelectionTests
{
    private static readonly DateTimeOffset MidGame = new(2026, 8, 3, 0, 48, 13, TimeSpan.Zero);

    /// <summary>Production's default, stated here so these tests read the rule off the
    /// configuration rather than off a constant of their own.</summary>
    private static readonly TimeSpan ReconciliationWindow =
        TimeSpan.FromDays(new CaptureOptions().ReconciliationDays);

    [Fact]
    public async Task AGameThatEndedHoursAgo_IsNoLongerCapturedAsLive()
    {
        // Including one whose status is "Final - Weather Delay". capture.py treats any
        // status mentioning a delay as live, so it holds a socket on that finished game
        // for as long as it runs; capture checks finality first (docs/api-recon.md).
        Assert.DoesNotContain("8alsgvzc90ypwphl", await LiveGamesAsync(MidGame));
    }

    [Fact]
    public async Task AGameLongFinal_IsWatchedForLateReconciliation()
    {
        // TrackMan arrives days after finality (#68): 8alsgvzc90ypwphl completed on
        // 2026-08-02T02:32Z and its burst fired at 2026-08-03T14:32Z. Finality is where
        // live capture ends, not where listening does.
        var whenItsBurstFired = DateTimeOffset.Parse("2026-08-03T14:32:00Z").ToUniversalTime();

        Assert.Equal(
            CaptureIntent.Reconciliation,
            await IntentAsync("8alsgvzc90ypwphl", whenItsBurstFired));
    }

    [Fact]
    public async Task AGameFinalForLongerThanTheWindow_IsLetGo()
    {
        // The bound: a quiet socket on a game nothing will ever be said about again is
        // the dead-socket trap Capture__CaptureAll exists to avoid.
        var wellAfter = DateTimeOffset.Parse("2026-08-20T00:00:00Z").ToUniversalTime();

        Assert.Equal(CaptureIntent.None, await IntentAsync("8alsgvzc90ypwphl", wellAfter));
    }

    [Fact]
    public async Task TheReconciliationWatch_CanBeTurnedOff()
    {
        var whenItsBurstFired = DateTimeOffset.Parse("2026-08-03T14:32:00Z").ToUniversalTime();

        Assert.Equal(
            CaptureIntent.None,
            await IntentAsync("8alsgvzc90ypwphl", whenItsBurstFired, TimeSpan.Zero));
    }

    [Fact]
    public async Task AGameInProgress_IsCapturedAsLive()
    {
        // The watch is a second reason to listen, not a replacement for the first one: a
        // live game still gets a live game's cadence.
        Assert.Equal(CaptureIntent.Live, await IntentAsync("qk2oug9ikob2a1hl", MidGame));
    }

    [Fact]
    public async Task AGameThatJustEnded_IsHeldThroughTheGracePeriod()
    {
        // Status transitions lag and late corrections are real, so a game is let go a
        // while after it reports complete, not the moment it does.
        var justAfter = DateTimeOffset.Parse("2026-08-02T02:40:00Z").ToUniversalTime();

        Assert.Contains("8alsgvzc90ypwphl", await LiveGamesAsync(justAfter));
    }

    [Fact]
    public async Task AGameAboutToStart_IsConnectedToAhead_AndAGhostEntryIsNotCampedOnAsLive()
    {
        // gnja1cz7onrn3lmt is scheduled for 2026-08-02T23:30Z and never starts.
        var shortlyBefore = DateTimeOffset.Parse("2026-08-02T23:00:00Z").ToUniversalTime();
        var theNextDay = DateTimeOffset.Parse("2026-08-03T18:00:00Z").ToUniversalTime();

        Assert.Contains("gnja1cz7onrn3lmt", await LiveGamesAsync(shortlyBefore));
        Assert.DoesNotContain("gnja1cz7onrn3lmt", await LiveGamesAsync(theNextDay));
    }

    [Fact]
    public async Task AGameWhoseStatusNeverReachesFinal_IsWatchedAnyway_UntilTheWindowCloses()
    {
        // The status vocabulary is not closed (api-recon quirk 16), so a game the
        // provider never closes out is a real possibility — and it would reconcile its
        // tracking into an empty room. A ghost entry is indistinguishable from one in the
        // payload, so both are watched: a ghost costs a quiet socket for a few days.
        var theNextDay = DateTimeOffset.Parse("2026-08-03T18:00:00Z").ToUniversalTime();

        // Measured off the configured window rather than a date of its own: this asserts
        // that the watch *closes*, which is the property, and raising
        // ReconciliationDays must not read as a broken test.
        var start = (await ScheduledGamesAsync())
            .Single(game => game.GameId == "gnja1cz7onrn3lmt").ScheduledStart!.Value;
        var afterTheWindow = start + ReconciliationWindow + TimeSpan.FromDays(1);

        Assert.Equal(CaptureIntent.Reconciliation, await IntentAsync("gnja1cz7onrn3lmt", theNextDay));
        Assert.Equal(CaptureIntent.None, await IntentAsync("gnja1cz7onrn3lmt", afterTheWindow));
    }

    [Fact]
    public async Task AGameStillDaysAway_IsNotConnectedToAtAll()
    {
        // The guard on the branch above: the watch is measured from a start that has
        // passed, so a game whose start is still ahead must not read as one that is over.
        var daysBefore = DateTimeOffset.Parse("2026-07-30T00:00:00Z").ToUniversalTime();

        Assert.Equal(CaptureIntent.None, await IntentAsync("gnja1cz7onrn3lmt", daysBefore));
    }

    private static async Task<IReadOnlyList<string>> LiveGamesAsync(DateTimeOffset now)
    {
        return [.. (await ScheduledGamesAsync())
            .Where(game => Schedule.IntentFor(game, now, ReconciliationWindow) == CaptureIntent.Live)
            .Select(game => game.GameId)];
    }

    private static async Task<CaptureIntent> IntentAsync(
        string gameId, DateTimeOffset now, TimeSpan? reconciliationWindow = null)
    {
        var game = (await ScheduledGamesAsync()).Single(scheduled => scheduled.GameId == gameId);
        return Schedule.IntentFor(game, now, reconciliationWindow ?? ReconciliationWindow);
    }

    private static async Task<IReadOnlyList<ScheduledGame>> ScheduledGamesAsync()
    {
        var body = await File.ReadAllBytesAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "games-index-20260803T004813Z.json"));

        return Schedule.Parse(body);
    }
}
