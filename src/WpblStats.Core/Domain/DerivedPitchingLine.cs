namespace WpblStats.Core.Domain;

/// <summary>
/// One player's complete pitching line for one game, derived from play-by-play and
/// proven by reconciliation before it is stored. Only final, reconciled games have
/// derived lines; aggregates are built from these.
/// </summary>
public class DerivedPitchingLine
{
    public int Id { get; set; }

    public int GameId { get; set; }
    public Game? Game { get; set; }

    public int TeamId { get; set; }
    public Team? Team { get; set; }

    public int PlayerId { get; set; }
    public Player? Player { get; set; }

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
}
