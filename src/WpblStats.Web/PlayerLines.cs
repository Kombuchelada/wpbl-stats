using WpblStats.Core.Derived;
using WpblStats.Core.Domain;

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
