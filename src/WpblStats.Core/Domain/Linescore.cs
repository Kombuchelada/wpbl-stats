namespace WpblStats.Core.Domain;

/// <summary>One team's inning-by-inning line for one game, with R/H/E totals.</summary>
public class Linescore
{
    public int Id { get; set; }

    public int GameId { get; set; }
    public Game? Game { get; set; }

    public int TeamId { get; set; }
    public Team? Team { get; set; }

    /// <summary>Runs per inning in inning order; shorter than the game while it's in progress.</summary>
    public List<int> InningRuns { get; set; } = [];

    public int Runs { get; set; }
    public int Hits { get; set; }
    public int Errors { get; set; }
}
