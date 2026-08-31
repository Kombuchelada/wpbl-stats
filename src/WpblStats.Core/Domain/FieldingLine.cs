namespace WpblStats.Core.Domain;

/// <summary>
/// One player's fielding in one game, as the provider's boxscore reports it.
/// <para>
/// Unlike batting and pitching this line is <em>taken, not derived</em>: there is no
/// <c>DerivedFieldingLine</c> beside it and never will be from this feed. Play narratives
/// name a fielder loosely and often not at all ("grounded out to short", "flied into
/// double play"), so a putout cannot be rebuilt from them — which means there is nothing
/// for Reconciliation to prove and no <c>LineSource</c> to record. These figures are the
/// league's in every game, which is the standing property `/about` states once rather than
/// anything a page discloses game by game (ADR-0011).
/// </para>
/// <para>
/// The provider always sends <c>po</c>, <c>a</c> and <c>e</c> — including at zero, unlike
/// the hitting and pitching groups — and omits the other four unless they are non-zero
/// (api-recon caveat 37), so every one of them reads 0 when absent.
/// </para>
/// </summary>
public class FieldingLine
{
    public int Id { get; set; }

    public int GameId { get; set; }
    public Game? Game { get; set; }

    public int TeamId { get; set; }
    public Team? Team { get; set; }

    public int PlayerId { get; set; }
    public Player? Player { get; set; }

    /// <summary>Position string as provided, e.g. "2b", "p/cf" — verbatim, cased for display.</summary>
    public string Position { get; set; } = "";

    public int Putouts { get; set; }
    public int Assists { get; set; }
    public int Errors { get; set; }

    /// <summary>
    /// Double plays she took part in — the provider's <c>indp</c>. Charged to every
    /// fielder who touched the ball, so three players carry 1 for one double play and the
    /// team total is 1, not 3 (api-recon caveat 38). It sums correctly down a player's own
    /// season and never across a team's players.
    /// </summary>
    public int DoublePlays { get; set; }

    /// <summary>
    /// Bases stolen with her in the battery — the provider's <c>sba</c>. Charged to the
    /// catcher <em>and</em> the pitcher of record, so it does not sum across a team either
    /// (api-recon caveat 38). Not "stolen bases allowed by the catcher".
    /// </summary>
    public int StolenBasesAllowed { get; set; }

    /// <summary>Runners caught stealing with her in the battery — <c>csb</c>, charged like <see cref="StolenBasesAllowed"/>.</summary>
    public int CaughtStealingBy { get; set; }

    public int PassedBalls { get; set; }

    /// <summary>
    /// Catcher's interference. Stored for completeness against the provider's vocabulary
    /// and rendered nowhere: it appears on every team's totals and has never once been
    /// non-zero on a player in any archived boxscore (api-recon caveat 37).
    /// </summary>
    public int CatcherInterference { get; set; }

    /// <summary>Total chances — the denominator of <see cref="FieldingPercentage"/>.</summary>
    public int TotalChances => FieldingChances.Total(Putouts, Assists, Errors);

    /// <summary>Null when she had no chance at all — rendered as "—" rather than a perfect 1.000.</summary>
    public double? FieldingPercentage => FieldingChances.Percentage(Putouts, Assists, Errors);
}
