namespace WpblStats.Core.Domain;

public class Game
{
    public int Id { get; set; }

    /// <summary>Presto's opaque game id — the upsert key.</summary>
    public required string ProviderId { get; set; }

    public int SeasonId { get; set; }
    public Season? Season { get; set; }

    public int HomeTeamId { get; set; }
    public Team? HomeTeam { get; set; }

    public int AwayTeamId { get; set; }
    public Team? AwayTeam { get; set; }

    /// <summary>Provider status string, e.g. "Not Started", "In Progress - Top of 3rd", "Final - Weather Delay".</summary>
    public string Status { get; set; } = "";

    public string GameType { get; set; } = "";
    public bool CountsInStandings { get; set; }

    public DateTimeOffset? ScheduledStart { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>The provider's <c>updated_at</c> — games get corrected post-hoc, so track their clock.</summary>
    public DateTimeOffset? SourceUpdatedAt { get; set; }

    /// <summary>The <c>source_updated_at</c> of the newest boxscore snapshot ingested for this game.</summary>
    public DateTimeOffset? BoxscoreUpdatedAt { get; set; }

    public int HomeScore { get; set; }
    public int AwayScore { get; set; }

    /// <summary>
    /// The reconciliation discrepancies of the newest final boxscore, when there are
    /// any. A non-empty list quarantines the game: its derived lines are dropped and it
    /// is excluded from every aggregate until a corrected snapshot reconciles.
    /// </summary>
    public List<string> QuarantineReasons { get; set; } = [];

    public bool IsQuarantined => QuarantineReasons.Count > 0;
}
