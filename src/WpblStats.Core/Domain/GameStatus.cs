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

    /// <summary>
    /// Whether the game has not begun. Recognized rather than inferred from the absence of
    /// the other two: a status nobody here has seen — a postponement, say — is not a game
    /// that is about to start, and the callers that ask this are deciding whether an entry
    /// may be hidden (<see cref="Curation.SupersededEntries"/>).
    /// </summary>
    public static bool IsNotStarted(string status) =>
        status.StartsWith("Not Started", StringComparison.Ordinal);
}
