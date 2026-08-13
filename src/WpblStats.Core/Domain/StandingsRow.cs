namespace WpblStats.Core.Domain;

/// <summary>
/// A team's line in the standings, as the league published it. Ingested from
/// <c>GET /v1/seasons/&lt;sid&gt;/standings</c> rather than computed from the games we
/// hold: the provider ranks its own teams, and the ranking — including what happens to
/// two teams level on record — is theirs to make (docs/api-recon.md caveat 4).
/// </summary>
public class StandingsRow
{
    public int Id { get; set; }

    public int SeasonId { get; set; }
    public Season? Season { get; set; }

    public int TeamId { get; set; }
    public Team? Team { get; set; }

    /// <summary>
    /// Where the provider listed this team, zero-based — the order the table renders in.
    /// It is stored because <see cref="Rank"/> alone cannot order the table: a shared
    /// rank leaves two rows level, and the league has published no tiebreaker to settle
    /// them with (the payload says so itself, <c>tiebreak_policy: "unresolved"</c>).
    /// </summary>
    public int Position { get; set; }

    /// <summary>The provider's rank, which repeats across teams it calls tied.</summary>
    public int Rank { get; set; }

    /// <summary>Whether the provider says this rank is shared.</summary>
    public bool Tied { get; set; }

    public int Wins { get; set; }
    public int Losses { get; set; }
    public int Ties { get; set; }

    /// <summary>The provider's own winning percentage, not one derived from W and L —
    /// their table, their arithmetic, including how they round it.</summary>
    public double WinningPercentage { get; set; }

    public double GamesBehind { get; set; }
    public int RunDifferential { get; set; }

    /// <summary>
    /// How far into the season the provider's calculation reached. The staleness guard:
    /// a snapshot that knows less than the row already holds never replaces it.
    /// </summary>
    public DateTimeOffset? SourceThrough { get; set; }

    /// <summary>The Archive key this row's values were read from (CONTEXT.md, "Provenance").</summary>
    [Provenance]
    public string SnapshotKey { get; set; } = "";
}
