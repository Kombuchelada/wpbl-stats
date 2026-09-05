namespace WpblStats.Core.Domain;

/// <summary>
/// Which round of the postseason a game belongs to — the second axis, and an empty one.
/// Nothing writes it (ADR-0012, issue #212): it is declared so that building a bracket
/// later is a matter of filling a column rather than migrating every total that keys on
/// <see cref="GamePhase"/>.
/// </summary>
/// <remarks>
/// It is deliberately not folded into the phase. If <see cref="GamePhase"/> carried the
/// rounds, every aggregate would have to remember to sum two of them to get a player's
/// postseason, and the one that forgot would be silently half-right — a number that is
/// wrong in a way no disagreement, no reconciliation and no reader can see.
/// <para>
/// The two members are the league's own vocabulary and its own structure: the
/// <c>game_type</c> taxonomy is two-level, and <c>postseason</c>'s eleven posts are exactly
/// <c>playoffs</c>' six plus <c>championship</c>' five (docs/api-recon.md § "The league's
/// <c>game_type</c> taxonomy"). What is missing before this can be filled in is the join —
/// <c>stats_game_id</c> is empty on all eleven posts until each game goes final.
/// </para>
/// </remarks>
public enum GameRound
{
    /// <summary>The two best-of-three semi-finals — Series A is the 1/4 seeds, Series B the 2/3.</summary>
    Playoffs,

    /// <summary>The best-of-five WPBL Championship the two series winners play.</summary>
    Championship,
}
