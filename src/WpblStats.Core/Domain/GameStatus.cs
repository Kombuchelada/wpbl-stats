namespace WpblStats.Core.Domain;

/// <summary>
/// Interprets the provider's free-form status strings ("Not Started",
/// "In Progress - Top of 3rd", "Final - Weather Delay") by prefix.
/// </summary>
public static class GameStatus
{
    public static bool IsFinal(string status) =>
        status.StartsWith("Final", StringComparison.Ordinal);

    public static bool IsInProgress(string status) =>
        status.StartsWith("In Progress", StringComparison.Ordinal);
}
