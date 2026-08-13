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
    /// snapshot for, so its numbers are expected to change.
    /// </summary>
    /// <remarks>
    /// Suspension excludes it too, and deliberately over-excludes. How the provider
    /// represents a game finished on a later date is exactly what #49 is open about — we do
    /// not know whether the flag is cleared when the game is completed, so a resumed game
    /// may carry it for ever and never be called settled here. That costs a short lifetime
    /// on a handful of pages; guessing the other way would call a game settled while it was
    /// still being played. Settling is revocable regardless (CONTEXT.md), so nothing
    /// downstream may treat this as permanent.
    /// </remarks>
    public static bool IsSettled(string status, bool isQuarantined, bool isSuspended) =>
        GameStatus.IsFinal(status) && !isQuarantined && !isSuspended;

    /// <inheritdoc cref="IsSettled(string, bool, bool)"/>
    public static bool IsSettled(Game game) =>
        IsSettled(game.Status, game.IsQuarantined, game.IsSuspended);
}
