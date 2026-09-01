namespace WpblStats.Web.Freshness;

/// <summary>
/// How long a page can be reused, expressed as a rung on a ladder rather than a number of
/// seconds — ordered from the shortest-lived to the longest, so the minimum of two tiers is
/// the smaller value.
/// </summary>
public enum FreshnessTier
{
    /// <summary>Something the page draws on is still to be played.</summary>
    Live,

    /// <summary>
    /// Everything the page draws on is settled, in a season the league is still playing.
    /// Settling is revocable (CONTEXT.md), which this tier is deliberately close to.
    /// </summary>
    SettledThisSeason,

    /// <summary>
    /// Everything the page draws on is settled and so is the rest of its season — the
    /// permanent archive a completed season becomes.
    /// </summary>
    SettledSeasonOver,

    /// <summary>Copy. Only a deploy changes it, and a deploy can purge.</summary>
    Copy,
}

/// <summary>
/// The settledness of the things one page draws on — the domain state its freshness is
/// computed from, lifted out of the database so the rule below can be exercised without one.
/// </summary>
/// <param name="SubjectSettled">Whether the page's own subject — its game, its team — is settled.</param>
/// <param name="SeasonSettled">Whether every game of the season behind it is settled.</param>
public readonly record struct SettlementState(bool SubjectSettled, bool SeasonSettled);

/// <summary>
/// A page's freshness: what it is safe to let a cache reuse, and the <c>Cache-Control</c>
/// that says so (ADR-0007).
/// </summary>
/// <remarks>
/// An owned type rather than a header each page sets for itself. The rule has to be
/// consistent to be correct and its failure mode is silent — a page that forgets is simply
/// wrong for as long as the header it did not write says it is, with nothing to notice.
/// Having it here also means the rule can be unit-tested without HTTP.
/// </remarks>
public readonly record struct PageFreshness(FreshnessTier Tier)
{
    /// <summary>
    /// What a browser may reuse, flat across every tier and never scaled by one.
    /// </summary>
    /// <remarks>
    /// The browser cache is the one cache nothing can reach: a reader holding a corrected
    /// number keeps it, and a reload does not always dislodge it. So it stays on the
    /// tightest leash the mechanism allows. This is also what makes revocable settling safe
    /// — under a tier-scaled <c>max-age</c> a reader would hold a superseded box score for
    /// hours (#87, #49) — and it is ADR-0007's second decision.
    /// </remarks>
    public static readonly TimeSpan BrowserTtl = TimeSpan.FromSeconds(30);

    /// <summary>
    /// What a shared cache may reuse, per tier. Uniform at 60 seconds today, on purpose:
    /// ADR-0007 point 7 ships the mechanism and not the long TTLs, because the ceiling
    /// today is a decision about nine settled pages, and because stripping <c>Age</c> at
    /// Caddy makes effective staleness the origin cache's age *plus* this — bounded and
    /// harmless at a minute, and the thing to address before any of these widen.
    /// <para>
    /// The destination recorded in ADR-0007 is a day for <see cref="FreshnessTier.SettledThisSeason"/>
    /// and a year for <see cref="FreshnessTier.SettledSeasonOver"/>. Widening is one edit
    /// per line here, and two things have to be true first. The <c>Age</c> header, per the
    /// ADR. And the layout's footer notice, which counts the games publishing the league's
    /// own figures across the whole league on every page there is: a settled box score is
    /// on <see cref="FreshnessTier.SettledThisSeason"/> while that count can still move, so
    /// widening that tier stales the footer of a page whose own numbers are right. It is
    /// invisible at a minute and would be a day's wrong count at the destination.
    /// <see cref="FreshnessTier.Copy"/> has it too, for the same reason and with nothing
    /// but a deploy to correct it.
    /// </para>
    /// <para>
    /// <see cref="FreshnessTier.SettledSeasonOver"/> used to be exempt, because a new
    /// disagreement unsettled the season that put a page on that tier. Issue #171 took the
    /// disagreement out of <see cref="Settlement.IsSettled"/> — nothing is held back, so
    /// there is nothing for it to unsettle — and the exemption went with it: a completed
    /// season can now have a line flip between the two records under a page held for a
    /// year, either because the provider republished a box score or because a parser change
    /// was deployed and re-derived it. The second of those is a deploy and a deploy can
    /// purge; the first is not, and is the case to answer before this line moves off a
    /// minute (#120).
    /// </para>
    /// </summary>
    private static readonly IReadOnlyDictionary<FreshnessTier, TimeSpan> EdgeTtls =
        new Dictionary<FreshnessTier, TimeSpan>
        {
            [FreshnessTier.Live] = TimeSpan.FromSeconds(60),
            [FreshnessTier.SettledThisSeason] = TimeSpan.FromSeconds(60),
            [FreshnessTier.SettledSeasonOver] = TimeSpan.FromSeconds(60),
            [FreshnessTier.Copy] = TimeSpan.FromSeconds(60),
        };

    /// <summary>What Cloudflare may reuse this page for.</summary>
    public TimeSpan EdgeTtl => EdgeTtls[Tier];

    /// <summary>The header itself. <c>public</c> so the shared cache is allowed to hold it at all.</summary>
    public string CacheControl =>
        $"public, max-age={Seconds(BrowserTtl)}, s-maxage={Seconds(EdgeTtl)}";

    /// <summary>
    /// The freshness of a page, or null for a path this site declares nothing about.
    /// </summary>
    /// <remarks>
    /// A page's freshness is the minimum over everything it draws on, which is why the
    /// player case does not read like the route it serves: her page marks where she leads
    /// the league, so it draws on every game in the season and not only on her team's.
    /// </remarks>
    public static PageFreshness? Of(PageSubject subject, SettlementState state) =>
        subject.Kind switch
        {
            PageSubjectKind.None => null,

            PageSubjectKind.Copy => new PageFreshness(FreshnessTier.Copy),

            // A box score is settled when its game is; a team page draws on its own games
            // and on nothing else the season can move.
            PageSubjectKind.Game or PageSubjectKind.Team =>
                new PageFreshness(TierOf(state.SubjectSettled, state.SeasonSettled)),

            // Her own games, and the league she is marked as leading.
            PageSubjectKind.Player => new PageFreshness(Min(
                TierOf(state.SubjectSettled, state.SeasonSettled),
                TierOf(state.SeasonSettled, state.SeasonSettled))),

            // A leaderboard, the schedule, /quarantine: the whole league, so never
            // settled while the league is playing.
            PageSubjectKind.League =>
                new PageFreshness(TierOf(state.SeasonSettled, state.SeasonSettled)),

            _ => null,
        };

    private static FreshnessTier TierOf(bool settled, bool seasonSettled) =>
        !settled ? FreshnessTier.Live
        : seasonSettled ? FreshnessTier.SettledSeasonOver
        : FreshnessTier.SettledThisSeason;

    private static FreshnessTier Min(FreshnessTier left, FreshnessTier right) =>
        left < right ? left : right;

    private static int Seconds(TimeSpan ttl) => (int)ttl.TotalSeconds;
}
