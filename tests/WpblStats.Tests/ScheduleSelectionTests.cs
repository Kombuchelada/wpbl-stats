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

    [Fact]
    public async Task AGameInProgress_IsCaptured()
    {
        Assert.Contains("qk2oug9ikob2a1hl", await LiveGamesAsync(MidGame));
    }

    [Fact]
    public async Task AGameThatEndedHoursAgo_IsLetGo()
    {
        // Including one whose status is "Final - Weather Delay". capture.py treats any
        // status mentioning a delay as live, so it holds a socket on that finished game
        // for as long as it runs; capture checks finality first (docs/api-recon.md).
        Assert.DoesNotContain("8alsgvzc90ypwphl", await LiveGamesAsync(MidGame));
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
    public async Task AGameAboutToStart_IsConnectedToAhead_ButAGhostEntryIsNot()
    {
        // gnja1cz7onrn3lmt is scheduled for 2026-08-02T23:30Z and never starts.
        var shortlyBefore = DateTimeOffset.Parse("2026-08-02T23:00:00Z").ToUniversalTime();
        var theNextDay = DateTimeOffset.Parse("2026-08-03T18:00:00Z").ToUniversalTime();

        Assert.Contains("gnja1cz7onrn3lmt", await LiveGamesAsync(shortlyBefore));
        Assert.DoesNotContain("gnja1cz7onrn3lmt", await LiveGamesAsync(theNextDay));
    }

    private static async Task<IReadOnlyList<string>> LiveGamesAsync(DateTimeOffset now)
    {
        var body = await File.ReadAllBytesAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "games-index-20260803T004813Z.json"));

        return [.. Schedule.Parse(body)
            .Where(game => Schedule.ShouldCapture(game, now))
            .Select(game => game.GameId)];
    }
}
