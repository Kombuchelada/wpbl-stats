using WpblStats.Core.Domain;

namespace WpblStats.Web;

/// <summary>Display-text fallbacks shared by the reference pages.</summary>
public static class Display
{
    // Names can be blank upstream; fall back to the provider id rather than hiding the row.
    public static string TeamLabel(Team? team) =>
        team is null || team.Name.Length == 0 ? team?.ProviderId ?? "(unknown)" : team.Name;

    public static string PlayerLabel(Player player) =>
        player.Name.Length == 0 ? player.ProviderId : player.Name;

    public static string StartLabel(DateTimeOffset? scheduledStart) =>
        scheduledStart?.ToString("yyyy-MM-dd HH:mm 'UTC'") ?? "TBD";

    public static string HalfInningLabel(InningHalf half, int inning) =>
        $"{(half == InningHalf.Top ? "Top" : "Bottom")} {Ordinal(inning)}";

    private static string Ordinal(int number) => number switch
    {
        _ when number % 100 is 11 or 12 or 13 => $"{number}th",
        _ when number % 10 == 1 => $"{number}st",
        _ when number % 10 == 2 => $"{number}nd",
        _ when number % 10 == 3 => $"{number}rd",
        _ => $"{number}th",
    };
}
