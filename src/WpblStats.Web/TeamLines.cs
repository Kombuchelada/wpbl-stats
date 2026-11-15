using WpblStats.Core.Derived;
using WpblStats.Core.Domain;

namespace WpblStats.Web;

/// <param name="Line">
/// A season line used as an accumulator rather than read from the database: the entity is
/// where this project's rate math lives, so a per-player subtotal gets AVG/OBP/SLG/OPS —
/// and ERA/WHIP — from the same code the season tables use.
/// </param>
public sealed record TeamBatter(Player Player, SeasonBattingLine Line);

/// <param name="Line">As <see cref="TeamBatter"/>'s.</param>
public sealed record TeamPitcher(Player Player, SeasonPitchingLine Line);

/// <summary>
/// A club's batting and pitching in one <see cref="GamePhase"/>: a row per player and the
/// Total the rows add up to. One of these is a section of a team page (ADR-0012, issue
/// #215) — its season, and its postseason under it, each Total summing its own section and
/// nothing else.
/// </summary>
/// <remarks>
/// Built by <see cref="From"/> from the club's own published game lines and never read
/// from the season-line tables. One of those carries a single <c>TeamId</c> — the club of
/// the player's last game in the family (<c>SeasonAggregator</c>) — so filtering them by
/// team would credit a traded player's whole season to whichever club she finished at, and
/// the rows would stop summing to the total printed under them.
/// </remarks>
public sealed record TeamLines
{
    public required GamePhase Phase { get; init; }

    /// <summary>
    /// One row per player who has batted for this club in this phase, most plate
    /// appearances first, and the same for pitchers by outs recorded. The order is playing
    /// time rather than a rate: it puts the everyday lineup and the rotation at the top
    /// without making either table an unlabelled fourth leaderboard, and the boards are one
    /// click away for a reader who wants ranking.
    /// </summary>
    public IReadOnlyList<TeamBatter> Batters { get; init; } = [];
    public IReadOnlyList<TeamPitcher> Pitchers { get; init; } = [];

    /// <summary>The Total row, off the same accumulator the rows are.</summary>
    public SeasonBattingLine Batting { get; init; } = new();
    public SeasonPitchingLine Pitching { get; init; } = new();

    /// <summary>
    /// Whether this phase has anything to show. What decides that a postseason section is
    /// absent rather than empty: two of the four clubs are not in Series A, and an empty
    /// Total under a Postseason heading says one of them played and scored nothing.
    /// </summary>
    public bool IsEmpty => Batters.Count == 0 && Pitchers.Count == 0;

    /// <summary>
    /// One club's section, from its own published lines in one phase — derived where that
    /// was proved, the league's where it was not (ADR-0011).
    /// </summary>
    /// <remarks>
    /// The rows and the total come off one list through one accumulator, which is what
    /// makes the column of players add up to the figure under it: there is no second
    /// summation to drift from the first. Splitting by phase before the accumulator rather
    /// than after is the same guarantee across the other axis — a September at-bat cannot
    /// reach an August Total, because it is never handed to it.
    /// </remarks>
    public static TeamLines From(
        GamePhase phase,
        IReadOnlyList<PublishedBattingLine> battingLines,
        IReadOnlyList<PublishedPitchingLine> pitchingLines)
    {
        var batting = new SeasonBattingLine();
        foreach (var line in battingLines)
            Accumulate(batting, line);

        var pitching = new SeasonPitchingLine();
        foreach (var line in pitchingLines)
            Accumulate(pitching, line);

        return new TeamLines
        {
            Phase = phase,
            Batting = batting,
            Pitching = pitching,
            // Grouped by her canonical page and not by the Player instance: these are
            // AsNoTracking reads, so EF resolves no identities and every line carries its
            // own copy of her. And not by the player id either, so that a woman two of
            // whose ids played for this club in one phase is one row (issue #227).
            Batters = battingLines
                .GroupBy(l => l.Player!.CanonicalProviderId)
                .Select(group =>
                {
                    var line = new SeasonBattingLine();
                    foreach (var published in group)
                        Accumulate(line, published);
                    return new TeamBatter(group.First().Player!, line);
                })
                .OrderByDescending(row => row.Line.PlateAppearances)
                .ThenBy(row => Display.PlayerLabel(row.Player), StringComparer.Ordinal)
                .ToList(),
            Pitchers = pitchingLines
                .GroupBy(l => l.Player!.CanonicalProviderId)
                .Select(group =>
                {
                    var line = new SeasonPitchingLine();
                    foreach (var published in group)
                        Accumulate(line, published);
                    return new TeamPitcher(group.First().Player!, line);
                })
                .OrderByDescending(row => row.Line.Outs)
                .ThenBy(row => Display.PlayerLabel(row.Player), StringComparer.Ordinal)
                .ToList(),
        };
    }

    /// <summary>
    /// Adds one published line into a subtotal. Every category the published line carries,
    /// not only the ones the table prints: HBP, SF and SH are in no column here and OBP is
    /// wrong without them, and an accumulator that stopped at the printed columns would let
    /// a column added later render zeros with the sum-to-total test still green — rows and
    /// total come off this same method.
    /// <para>
    /// The category-by-category copy is a third of the sort issue #66 is open to collapse;
    /// <c>SeasonAggregator</c> owns the other two.
    /// </para>
    /// </summary>
    private static void Accumulate(SeasonBattingLine into, PublishedBattingLine line)
    {
        into.PlateAppearances += line.PlateAppearances;
        into.AtBats += line.AtBats;
        into.Runs += line.Runs;
        into.Hits += line.Hits;
        into.Doubles += line.Doubles;
        into.Triples += line.Triples;
        into.HomeRuns += line.HomeRuns;
        into.RunsBattedIn += line.RunsBattedIn;
        into.Walks += line.Walks;
        into.HitByPitch += line.HitByPitch;
        into.Strikeouts += line.Strikeouts;
        into.StolenBases += line.StolenBases;
        into.CaughtStealing += line.CaughtStealing;
        into.SacrificeFlies += line.SacrificeFlies;
        into.SacrificeHits += line.SacrificeHits;
        into.HitIntoDoublePlays += line.HitIntoDoublePlays;
    }

    private static void Accumulate(SeasonPitchingLine into, PublishedPitchingLine line)
    {
        into.Outs += line.Outs;
        into.Hits += line.Hits;
        into.Runs += line.Runs;
        into.EarnedRuns += line.EarnedRuns;
        into.Walks += line.Walks;
        into.HitByPitch += line.HitByPitch;
        into.Strikeouts += line.Strikeouts;
        into.HomeRuns += line.HomeRuns;
        into.BattersFaced += line.BattersFaced;
    }
}
