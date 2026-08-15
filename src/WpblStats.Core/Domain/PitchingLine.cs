namespace WpblStats.Core.Domain;

/// <summary>
/// One player's pitching line for one game, as the provider's boxscore reports it.
/// Stats Presto omitted (zero-valued) are stored as 0.
/// </summary>
public class PitchingLine
{
    public int Id { get; set; }

    public int GameId { get; set; }
    public Game? Game { get; set; }

    public int TeamId { get; set; }
    public Team? Team { get; set; }

    public int PlayerId { get; set; }
    public Player? Player { get; set; }

    /// <summary>The provider's 1-based pitching-change order within the game.</summary>
    public int AppearanceOrder { get; set; }

    /// <summary>Verbatim provider innings-pitched string, e.g. "2.2" (baseball thirds notation).</summary>
    public string InningsPitched { get; set; } = "";

    public int BattersFaced { get; set; }
    public int Hits { get; set; }
    public int Runs { get; set; }
    public int EarnedRuns { get; set; }
    public int Walks { get; set; }
    public int HitByPitch { get; set; }
    public int Strikeouts { get; set; }
    public int HomeRuns { get; set; }
}
