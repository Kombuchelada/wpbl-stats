using System.Globalization;
using System.Text.Json;

namespace WpblStats.Capture;

/// <summary>What the schedule says about one game — the few fields capture needs to
/// decide whether to hold a socket open, and nothing else.</summary>
public sealed record ScheduledGame(
    string GameId, string Status, DateTimeOffset? ScheduledStart, DateTimeOffset? CompletedAt);

/// <summary>
/// Reading the schedule, capture's way: enough of it to choose what to listen to, and no
/// more. The archived snapshot is the artifact — this parse only steers the sockets, so
/// it tolerates anything rather than rejecting a payload the Archive already holds.
/// </summary>
public static class Schedule
{
    /// <summary>Connect this long before first pitch: a spurious early connection is far
    /// cheaper than a missed frame.</summary>
    private static readonly TimeSpan PreGameLead = TimeSpan.FromMinutes(45);

    /// <summary>Keep listening this long past a completed game — status transitions lag,
    /// and late corrections are real.</summary>
    private static readonly TimeSpan PostGameGrace = TimeSpan.FromMinutes(30);

    /// <summary>Don't camp forever on a schedule entry that never transitions (the ghost
    /// entries in docs/api-recon.md).</summary>
    private static readonly TimeSpan StaleGameCutoff = TimeSpan.FromHours(8);

    public static IReadOnlyList<ScheduledGame> Parse(ReadOnlySpan<byte> body)
    {
        using var document = JsonDocument.Parse(body.ToArray());
        if (!document.RootElement.TryGetProperty("games", out var games) || games.ValueKind != JsonValueKind.Array)
            return [];

        var scheduled = new List<ScheduledGame>();
        foreach (var game in games.EnumerateArray())
        {
            if (Text(game, "game_id") is not { Length: > 0 } gameId)
                continue;
            scheduled.Add(new ScheduledGame(
                gameId, Text(game, "status") ?? "",
                Instant(game, "scheduled_start"), Instant(game, "completed_at")));
        }
        return scheduled;
    }

    /// <summary>Is this game worth holding a socket open for at <paramref name="now"/>?</summary>
    public static bool ShouldCapture(ScheduledGame game, DateTimeOffset now)
    {
        var status = game.Status.ToLowerInvariant();

        // Finality is checked first, unlike in capture.py: a game that ended in a rain
        // delay reads "Final - Weather Delay", which its delay-means-live rule matches
        // forever, so it holds a socket on a finished game for as long as it runs.
        if (status.Contains("final") || status.Contains("complete"))
            return (game.CompletedAt ?? game.ScheduledStart) is { } ended && now - ended < PostGameGrace;

        if (status.Contains("in progress") || status.Contains("delay"))
            return true;

        if (game.ScheduledStart is not { } start)
            return false;

        return start - PreGameLead <= now && now <= start + StaleGameCutoff;
    }

    private static string? Text(JsonElement game, string name) =>
        game.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static DateTimeOffset? Instant(JsonElement game, string name) =>
        DateTimeOffset.TryParse(Text(game, name), CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
}
