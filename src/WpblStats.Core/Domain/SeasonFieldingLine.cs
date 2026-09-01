namespace WpblStats.Core.Domain;

/// <summary>
/// One player's season fielding aggregate, recomputed in full after each ingest like the
/// other two season lines — but summed from the <em>official</em> per-game
/// <see cref="FieldingLine"/>s rather than from derived ones, because fielding is taken
/// and not derived (see <see cref="FieldingLine"/>).
/// <para>
/// This was the precedent ADR-0011 extended to the other two families: fielding has been
/// summing the league's own figures since it was first shown, and the two consequences
/// that follow — a game the derivation could not prove still counts, and finality has to
/// be asked for explicitly rather than inherited from a derived line's existence — are now
/// true of all three. Only games the provider has called final and flagged as counting
/// toward the standings contribute, which is the same bar the other two use.
/// </para>
/// </summary>
public class SeasonFieldingLine
{
    public int Id { get; set; }

    public int SeasonId { get; set; }
    public Season? Season { get; set; }

    /// <summary>The team of the player's most recent game.</summary>
    public int TeamId { get; set; }
    public Team? Team { get; set; }

    public int PlayerId { get; set; }
    public Player? Player { get; set; }

    /// <summary>
    /// Every position she played this season, most games first, slash-separated — "c/1b".
    /// Built from the per-game position strings, which the provider already slash-joins
    /// for a player who moved during a game, and kept in its lower case: a scorecard
    /// prints C/1B and <c>Display.PositionLabel</c> is where that happens.
    /// </summary>
    public string Positions { get; set; } = "";

    public int Games { get; set; }
    public int Putouts { get; set; }
    public int Assists { get; set; }
    public int Errors { get; set; }
    public int DoublePlays { get; set; }
    public int StolenBasesAllowed { get; set; }
    public int CaughtStealingBy { get; set; }
    public int PassedBalls { get; set; }
    public int CatcherInterference { get; set; }

    public int TotalChances => FieldingChances.Total(Putouts, Assists, Errors);

    /// <summary>
    /// Null when she had no chance all season — rendered as "—", sorted last. Computed
    /// over the summed chances rather than averaged from the games': two .500 games over
    /// two and ten chances is .667, and averaging them would say .500.
    /// </summary>
    public double? FieldingPercentage => FieldingChances.Percentage(Putouts, Assists, Errors);
}
