namespace WpblStats.Capture;

/// <summary>
/// One WordPress collection on the league's site: the post type to ask for, and the
/// Archive prefix its snapshots land under.
/// </summary>
/// <remarks>
/// The prefix is an interface, not an implementation detail — ingest scans for it and the
/// Archive is append-only, so a prefix that changes orphans everything captured under the
/// old one (ADR-0003).
/// </remarks>
/// <param name="PostType">The <c>wp/v2</c> post type, e.g. <c>wpbl_game</c>.</param>
/// <param name="ArchivePrefix">Where its snapshots go, e.g. <c>wp/games/</c>.</param>
public sealed record LeagueCollection(string PostType, string ArchivePrefix)
{
    /// <summary>
    /// Everything capture reads from the league's site, in the order it reads it.
    /// <para>
    /// Ordered so that a collection's references are already archived when it arrives:
    /// venues and teams are what a game record points at, by WordPress post id, so they
    /// come first. Nothing enforces it — ingest heals a game whose venue landed late on
    /// the next poll — but capturing in reference order means the common case never needs
    /// the healing.
    /// </para>
    /// </summary>
    /// <summary>Portraits, bios and hometowns — the collection issue #33 added.</summary>
    public static LeagueCollection Players { get; } = new("wpbl_player", "wp/players/");

    public static LeagueCollection Venues { get; } = new("wpbl_venue", "wp/venues/");

    public static LeagueCollection Teams { get; } = new("wpbl_team", "wp/teams/");

    public static LeagueCollection Games { get; } = new("wpbl_game", "wp/games/");

    // Declared after the four it names: a static field initializer runs in declaration
    // order, so listing them above this point is four nulls in a list.
    public static readonly IReadOnlyList<LeagueCollection> All = [Players, Venues, Teams, Games];

    /// <summary>
    /// The Archive key for one page. Zero-padded so page 10 sorts after page 2, and under
    /// the <c>wp/</c> prefix because this is a different provider from the stats feed.
    /// </summary>
    public string SnapshotKey(string stamp, int page) => $"{ArchivePrefix}{stamp}-p{page:D2}.json";
}
