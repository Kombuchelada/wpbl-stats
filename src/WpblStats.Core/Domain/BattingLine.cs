namespace WpblStats.Core.Domain;

/// <summary>
/// One player's batting line for one game, as the provider's boxscore reports it.
/// Stats Presto omitted (zero-valued) are stored as 0.
/// </summary>
public class BattingLine
{
    public int Id { get; set; }

    public int GameId { get; set; }
    public Game? Game { get; set; }

    public int TeamId { get; set; }
    public Team? Team { get; set; }

    public int PlayerId { get; set; }
    public Player? Player { get; set; }

    /// <summary>Position string as provided, e.g. "2b", "p/cf".</summary>
    public string Position { get; set; } = "";

    public int LineupSpot { get; set; }

    /// <summary>Index within the team's boxscore player list — orders substitutes after starters at the same spot.</summary>
    public int EntryOrder { get; set; }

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
