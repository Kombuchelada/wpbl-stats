namespace WpblStats.Core.Domain;

/// <summary>
/// One player's pitching line for one game as the site publishes it, and which record it
/// came from (ADR-0011) — the pitching counterpart of <see cref="PublishedBattingLine"/>,
/// and everything said there applies here.
/// <para>
/// The two records differ in one field only: <see cref="PitchingLine"/> carries innings as
/// the provider's thirds-notation string and this carries outs, which
/// <see cref="Innings.ToOuts"/> converts on the way in.
/// </para>
/// </summary>
public class PublishedPitchingLine
{
    public int Id { get; set; }

    public int GameId { get; set; }
    public Game? Game { get; set; }

    public int TeamId { get; set; }
    public Team? Team { get; set; }

    public int PlayerId { get; set; }
    public Player? Player { get; set; }

    /// <summary>Which record the figures below came from — the disclosure a page reads.</summary>
    public LineSource Source { get; set; }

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
