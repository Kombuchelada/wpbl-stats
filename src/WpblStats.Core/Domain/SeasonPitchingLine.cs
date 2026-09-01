namespace WpblStats.Core.Domain;

/// <summary>
/// One player's season pitching aggregate, recomputed in full from published per-game
/// lines after each ingest. Every final game she appeared in contributes, whichever record
/// each of those lines came from (ADR-0011). Rate stats are computed, not stored.
/// </summary>
public class SeasonPitchingLine
{
    public int Id { get; set; }

    public int SeasonId { get; set; }
    public Season? Season { get; set; }

    /// <summary>The team of the player's most recent game.</summary>
    public int TeamId { get; set; }
    public Team? Team { get; set; }

    public int PlayerId { get; set; }
    public Player? Player { get; set; }

    public int Games { get; set; }

    /// <summary>Outs recorded — thirds of an inning (see <see cref="Innings"/>).</summary>
    public int Outs { get; set; }

    public int BattersFaced { get; set; }
    public int Hits { get; set; }
    public int Runs { get; set; }
    public int EarnedRuns { get; set; }
    public int Walks { get; set; }
    public int HitByPitch { get; set; }
    public int Strikeouts { get; set; }
    public int HomeRuns { get; set; }

    public string InningsPitched => Innings.FromOuts(Outs);

    /// <summary>Null when no outs were recorded — rendered as "—", sorted last.</summary>
    public double? EarnedRunAverage => Outs == 0 ? null : 27.0 * EarnedRuns / Outs;

    public double? Whip => Outs == 0 ? null : 3.0 * (Walks + Hits) / Outs;

    public double? StrikeoutsPerWalk => Walks == 0 ? null : (double)Strikeouts / Walks;
}
