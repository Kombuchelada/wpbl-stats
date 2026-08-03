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
}
