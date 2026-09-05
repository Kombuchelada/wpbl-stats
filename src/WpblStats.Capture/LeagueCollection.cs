namespace WpblStats.Capture;

/// <summary>
/// One WordPress collection on the league's site: the <c>wp/v2</c> route to ask for, and
/// the Archive prefix its snapshots land under.
/// </summary>
/// <remarks>
/// The prefix is an interface, not an implementation detail — ingest scans for it and the
/// Archive is append-only, so a prefix that changes orphans everything captured under the
/// old one (ADR-0003).
/// </remarks>
/// <param name="RestBase">
/// WordPress's own name for the last segment of a <c>wp/v2</c> route, e.g. <c>wpbl_game</c>.
/// Four of these are post types and one is a taxonomy; WordPress serves both under
/// <c>wp/v2</c> with the same envelope, the same <c>per_page</c> and the same
/// <c>X-WP-TotalPages</c>, so capture has no reason to know which it is asking for. The
/// field is not called <c>PostType</c> for exactly that reason (issue #208).
/// </param>
/// <param name="ArchivePrefix">Where its snapshots go, e.g. <c>wp/games/</c>.</param>
public sealed record LeagueCollection(string RestBase, string ArchivePrefix)
{
    /// <summary>
    /// Everything capture reads from the league's site, in the order it reads it.
    /// <para>
    /// Ordered so that a collection's references are already archived when it arrives:
    /// venues, teams and game types are what a game record points at — the first two by
    /// WordPress post id, the third by term id — so they come first. Nothing enforces it
    /// — ingest heals a game whose venue landed late on the next poll — but capturing in
    /// reference order means the common case never needs the healing.
    /// </para>
    /// </summary>
    /// <summary>Portraits, bios and hometowns — the collection issue #33 added.</summary>
    public static LeagueCollection Players { get; } = new("wpbl_player", "wp/players/");

    public static LeagueCollection Venues { get; } = new("wpbl_venue", "wp/venues/");

    public static LeagueCollection Teams { get; } = new("wpbl_team", "wp/teams/");

    /// <summary>
    /// The <c>game_type</c> taxonomy: five terms — <c>regular-season</c>, <c>playoffs</c>,
    /// <c>championship</c>, <c>postseason</c>, <c>exhibition</c> — and the only
    /// machine-readable source anywhere of the words "Championship Game 3". The Presto
    /// feed has never once emitted a <c>game_type</c> other than <c>regular</c>
    /// (docs/api-recon.md), so this is the second provider's answer to a question the
    /// first one will not answer.
    /// <para>
    /// Captured from before the postseason starts even though nothing reads the terms yet,
    /// because capture is unrepeatable and what is not recorded between the ninth of
    /// September and the twenty-second is gone (ADR-0012, "Capture has to start before
    /// anything reads it"; issue #208).
    /// </para>
    /// </summary>
    public static LeagueCollection GameTypes { get; } = new("game_type", "wp/game-types/");

    public static LeagueCollection Games { get; } = new("wpbl_game", "wp/games/");

    // Declared after the five it names: a static field initializer runs in declaration
    // order, so listing them above this point is five nulls in a list.
    public static readonly IReadOnlyList<LeagueCollection> All = [Players, Venues, Teams, GameTypes, Games];

    /// <summary>
    /// The Archive key for one page. Zero-padded so page 10 sorts after page 2, and under
    /// the <c>wp/</c> prefix because this is a different provider from the stats feed.
    /// </summary>
    public string SnapshotKey(string stamp, int page) => $"{ArchivePrefix}{stamp}-p{page:D2}.json";
}
