namespace WpblStats.Core.Domain;

/// <summary>
/// One player's complete batting line for one game, derived from play-by-play and
/// proven by reconciliation before it is stored. Unlike <see cref="BattingLine"/> (the
/// provider's sparse boxscore line), this carries every category. Only final,
/// reconciled games have derived lines; aggregates are built from these.
/// </summary>
public class DerivedBattingLine
{
    public int Id { get; set; }

    public int GameId { get; set; }
    public Game? Game { get; set; }

    public int TeamId { get; set; }
    public Team? Team { get; set; }

    public int PlayerId { get; set; }
    public Player? Player { get; set; }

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
