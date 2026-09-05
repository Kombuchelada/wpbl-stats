namespace WpblStats.Core.Domain;

/// <summary>
/// One player's season batting aggregate, recomputed in full from published per-game
/// lines after each ingest (the dataset is tiny; recomputation beats incremental
/// bookkeeping). Every final game she appeared in contributes, whichever record each of
/// those lines came from (ADR-0011). Rate stats are computed, not stored.
/// </summary>
public class SeasonBattingLine
{
    public int Id { get; set; }

    public int SeasonId { get; set; }
    public Season? Season { get; set; }

    /// <summary>
    /// Which phase of the season this is a total of, and the reason no published total can
    /// span two (ADR-0012, issue #213). It is part of the unique key alongside the season
    /// and the player, so a woman who played in both holds two rows and neither of them is
    /// the sum of the other's games.
    /// </summary>
    /// <remarks>
    /// Nothing about the figures below changes with it: a postseason slugging percentage
    /// is computed identically to a regular-season one, and the rate maths and computed
    /// properties on this class know nothing about phase. What it changes is who is
    /// allowed to read a row without saying which one they meant — every query over this
    /// table now names a phase, because the alternative is a read site that quietly sums
    /// across the boundary and renders a wrong number with nothing to show for it.
    /// </remarks>
    public GamePhase Phase { get; set; }

    /// <summary>The team of the player's most recent game.</summary>
    public int TeamId { get; set; }
    public Team? Team { get; set; }

    public int PlayerId { get; set; }
    public Player? Player { get; set; }

    public int Games { get; set; }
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

    public int TotalBases => Hits + Doubles + 2 * Triples + 3 * HomeRuns;

    /// <summary>Null when the denominator is empty — rendered as "—", sorted last.</summary>
    public double? BattingAverage => AtBats == 0 ? null : (double)Hits / AtBats;

    public double? OnBasePercentage
    {
        get
        {
            var denominator = AtBats + Walks + HitByPitch + SacrificeFlies;
            return denominator == 0 ? null : (double)(Hits + Walks + HitByPitch) / denominator;
        }
    }

    public double? Slugging => AtBats == 0 ? null : (double)TotalBases / AtBats;

    public double? Ops => OnBasePercentage + Slugging;
}
