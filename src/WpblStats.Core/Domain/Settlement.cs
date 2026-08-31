namespace WpblStats.Core.Domain;

/// <summary>
/// Whether a game's result can still change (CONTEXT.md, "Settled"). One predicate, so
/// that everything asking the question — today, the freshness a page declares — agrees on
/// the answer.
/// </summary>
public static class Settlement
{
    /// <summary>
    /// A game is settled when the league has finished with it.
    /// </summary>
    /// <remarks>
    /// A disagreement used to exclude a game here, because its numbers were being held
    /// back until a corrected snapshot arrived and were therefore expected to change.
    /// Since ADR-0011 nothing is held back — the lines a disagreement names publish the
    /// league's own figures — so what is left is a game the league has finished with,
    /// carrying a report about this site's reading of it. Settledness is a claim about the
    /// league's business being finished and not about the site having finished reading
    /// (CONTEXT.md, "Settled"), so that report has no business here.
    /// <para>
    /// What can still move a published figure is a parser change re-derived from the
    /// Archive, and that is true of every clean game too — the reattributions of ADR-0010
    /// moved names on games that always reconciled. It arrives as a deploy, which is the
    /// one moment ADR-0007 leaves a purge available. Nothing else about caching changed:
    /// the tiers are uniform at 60 seconds, and the note on <c>PageFreshness.EdgeTtls</c>
    /// carries what has to be true before they widen.
    /// </para>
    /// <para>
    /// Suspension excludes it and deliberately over-excludes. How the provider
    /// represents a game finished on a later date is exactly what #49 is open about — we do
    /// not know whether the flag is cleared when the game is completed, so a resumed game
    /// may carry it for ever and never be called settled here. That costs a short lifetime
    /// on a handful of pages; guessing the other way would call a game settled while it was
    /// still being played. Settling is revocable regardless (CONTEXT.md), so nothing
    /// downstream may treat this as permanent.
    /// </para>
    /// </remarks>
    public static bool IsSettled(string status, bool isSuspended) =>
        GameStatus.IsFinal(status) && !isSuspended;

    /// <inheritdoc cref="IsSettled(string, bool)"/>
    public static bool IsSettled(Game game) => IsSettled(game.Status, game.IsSuspended);
}
