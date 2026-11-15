using WpblStats.Core.Derived;
using WpblStats.Core.Domain;
using WpblStats.Data;

namespace WpblStats.Web;

/// <summary>
/// Everything a player page shows about one player in one <see cref="GamePhase"/>: her
/// three season lines and the game logs that add up to them. One of these is a section of
/// the page (ADR-0012, issue #215) — the player page loads two, a regular-season one and a
/// postseason one, and renders each through <c>PlayerStatTables</c>.
/// </summary>
/// <remarks>
/// The six fields travel together because they are one claim about one phase, and pulling
/// them apart is how a log ends up under a total that did not count it: a September row
/// beneath an August total reads as an arithmetic error rather than as a game from another
/// part of the year. Grouping them makes the phase a property of the whole set rather than
/// something six separate queries each have to remember.
/// </remarks>
public sealed record PlayerLines
{
    public required GamePhase Phase { get; init; }

    public SeasonBattingLine? Batting { get; init; }
    public SeasonPitchingLine? Pitching { get; init; }
    public SeasonFieldingLine? Fielding { get; init; }

    /// <summary>
    /// The lines she publishes for each game, whichever record they came from (ADR-0011):
    /// the derivation where it was proved, the league's box score where it was not. The
    /// same rows the season table above them is summed from, so a log and its total cannot
    /// disagree about which games she played.
    /// </summary>
    public IReadOnlyList<PublishedBattingLine> BattingLog { get; init; } = [];
    public IReadOnlyList<PublishedPitchingLine> PitchingLog { get; init; } = [];

    /// <summary>
    /// The official per-game fielding lines. There are no derived ones and no
    /// reconciliation over them at all (see <c>FieldingLine</c>).
    /// </summary>
    public IReadOnlyList<FieldingLine> FieldingLog { get; init; } = [];

    /// <summary>
    /// A line per club for a woman who played for more than one in this phase, in the
    /// order she played for them — the rows a traded player's season is printed as, over
    /// the combined line (<see cref="Batting"/> and its two siblings), which stays the one
    /// the leaderboards rank and qualification judges (#227). Empty for everyone else,
    /// which is nearly everyone: a woman with one club has one line and no breakdown of it
    /// to show.
    /// <para>
    /// Built from the same published and official lines the aggregator sums, with the same
    /// arithmetic (<see cref="SeasonLineSums"/>), so the rows add up to the combined line
    /// by construction. Per family, because the families are separate tables: a woman who
    /// batted for two clubs and pitched for one has a breakdown in the first and none in
    /// the second.
    /// </para>
    /// </summary>
    public IReadOnlyList<SeasonBattingLine> BattingByClub { get; init; } = [];
    public IReadOnlyList<SeasonPitchingLine> PitchingByClub { get; init; } = [];
    public IReadOnlyList<SeasonFieldingLine> FieldingByClub { get; init; } = [];

    /// <summary>
    /// What <see cref="BattingByClub"/> and its siblings are built with: the lines that
    /// count toward a season total, grouped by club in the order she first played for each
    /// and summed by <paramref name="sum"/> — or nothing, where they all name one club.
    /// </summary>
    /// <remarks>
    /// Never handed two phases' lines: the caller splits by phase first, the same split the
    /// logs are made with, so no row here can add September to August (ADR-0012).
    /// <para>
    /// A club is its canonical team id, not the team row a line names: the feed gives a club
    /// a second id for the postseason (docs/api-recon.md caveat 55), and two ids of one club
    /// are one row here as they are one team page (#235). Inside one phase's section the
    /// two never meet in the data the site holds today — the alias is a season of its own —
    /// so this is the rule stated where it would bite rather than a fix for a row seen.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<TSeason> ByClub<TLine, TSeason>(
        IEnumerable<TLine> lines,
        Func<TLine, Game> game,
        Func<TLine, Team> team,
        Func<IReadOnlyList<TLine>, TSeason> sum)
    {
        // The aggregator's gate and its order (SeasonAggregator), so each row counts exactly
        // the games the combined line does, and names its club the way that line does.
        var clubs = lines
            .Where(l => game(l).CountsTowardSeasonTotals)
            .OrderBy(l => game(l).ScheduledStart).ThenBy(l => game(l).Id)
            .GroupBy(l => team(l).CanonicalProviderId)
            .ToList();

        return clubs.Count > 1 ? clubs.Select(club => sum(club.ToList())).ToList() : [];
    }

    /// <summary>
    /// Whether this phase has anything to show. What decides that a section is absent
    /// rather than empty: an empty table under a Postseason heading says a woman was there
    /// and did nothing, which for most of a league whose semi-finals two clubs sat out is
    /// simply untrue.
    /// <para>
    /// Read off the season lines and not the logs, because those are the same games seen
    /// twice — a log row exists exactly where a line was aggregated from it.
    /// </para>
    /// </summary>
    public bool IsEmpty => Batting is null && Pitching is null && Fielding is null;

    /// <summary>
    /// The club this phase's lines put her on, or null where she has neither a batting nor
    /// a pitching line in it. Her fielding line is deliberately not consulted: it would
    /// name a club for a player the identity strip has always left clubless, which is a
    /// change to the page rather than to what is said about it.
    /// </summary>
    public Team? Club => Batting?.Team ?? Pitching?.Team;
}
