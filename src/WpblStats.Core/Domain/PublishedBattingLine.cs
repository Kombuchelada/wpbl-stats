namespace WpblStats.Core.Domain;

/// <summary>
/// One player's batting line for one game as the site publishes it, and which record it
/// came from (ADR-0011). Where Reconciliation proved the derivation the figures are
/// <see cref="DerivedBattingLine"/>'s; where it could not they are the league's, off
/// <see cref="BattingLine"/>. Only final games have published lines.
/// <para>
/// This table exists so the choice is resolved once. The two source tables keep their
/// exact meanings — a <see cref="DerivedBattingLine"/> row is still evidence that a
/// derivation succeeded, and a <see cref="BattingLine"/> row is still what the league
/// published — and neither is written to on account of the other. The alternative,
/// coalescing at each read site, puts the same fallback in the aggregator, the player game
/// log and the team page, where one site missing it renders a short total with nothing to
/// show for it.
/// </para>
/// <para>
/// The fifteen categories are the ones both source tables carry;
/// <see cref="PlateAppearances"/> is the sixteenth and the only one that is not simply
/// copied. Repeating them a third time is the accepted cost of the table (issue #66 is
/// open to collapse all three onto an owned type).
/// </para>
/// </summary>
public class PublishedBattingLine
{
    public int Id { get; set; }

    public int GameId { get; set; }
    public Game? Game { get; set; }

    public int TeamId { get; set; }
    public Team? Team { get; set; }

    public int PlayerId { get; set; }
    public Player? Player { get; set; }

    /// <summary>Which record the figures below came from — the disclosure a page reads.</summary>
    public LineSource Source { get; set; }

    /// <summary>
    /// Plate appearances. Derived directly on a <see cref="LineSource.Derived"/> line; on a
    /// <see cref="LineSource.League"/> one it is reconstructed as AB+BB+HBP+SF+SH, because
    /// it is the one figure the official box score does not carry and a blank would be
    /// worse than a reconstruction (ADR-0011).
    /// <para>
    /// That sum is short by any plate appearance ending in catcher's interference, which
    /// the box score charges to the catcher's fielding line and not to the batter. It is a
    /// footnote rather than a defect because the Archive holds no such plate appearance:
    /// <c>ci</c> is nonzero in none of the 31,627 captured objects and the key is not
    /// emitted at all, which is api-recon caveat 37's behaviour for a zero. The day it
    /// fires, one player's PA is one short and every other figure on her line is exact.
    /// </para>
    /// </summary>
    public int PlateAppearances { get; set; }

    public int AtBats { get; set; }
    public int Runs { get; set; }
    public int Hits { get; set; }
    public int Doubles { get; set; }
    public int Triples { get; set; }
    public int HomeRuns { get; set; }
    public int RunsBattedIn { get; set; }
    public int Walks { get; set; }
    public int HitByPitch { get; set; }
    public int Strikeouts { get; set; }
    public int StolenBases { get; set; }
    public int CaughtStealing { get; set; }
    public int SacrificeFlies { get; set; }
    public int SacrificeHits { get; set; }
    public int HitIntoDoublePlays { get; set; }
}
