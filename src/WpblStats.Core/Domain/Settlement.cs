namespace WpblStats.Core.Domain;

/// <summary>
/// Whether a game's result can still change (CONTEXT.md, "Settled"). One predicate, so
/// that everything asking the question — today, the freshness a page declares — agrees on
/// the answer.
/// </summary>
public static class Settlement
{
    /// <summary>
    /// A game is settled when the league has finished with it. Quarantine excludes a game
    /// that reads Final: a quarantined game is one the site is waiting on a corrected
    /// snapshot for, so its numbers are expected to change and its page is not settled.
    /// </summary>
    /// <remarks>
    /// Suspension is not a separate condition because the status already carries it — a
    /// game suspended mid-play does not read "Final" until the day it is finished (#49).
    /// Settling stays revocable regardless, which is why nothing downstream may treat this
    /// as permanent.
    /// </remarks>
    public static bool IsSettled(string status, bool isQuarantined) =>
        GameStatus.IsFinal(status) && !isQuarantined;

    /// <inheritdoc cref="IsSettled(string, bool)"/>
    public static bool IsSettled(Game game) => IsSettled(game.Status, game.IsQuarantined);
}
