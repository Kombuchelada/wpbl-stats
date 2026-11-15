using WpblStats.Core.Domain;

namespace WpblStats.Data;

/// <summary>
/// The arithmetic that turns per-game lines into a season line, one method per family —
/// the only copy of it. <see cref="SeasonAggregator"/> sums a woman's whole phase with it,
/// her page sums each club's games with it for a traded player's row per club, and a team
/// page sums each of its players and its Total with it, so no row anywhere can be added up
/// by different rules than the line it sits beside.
/// </summary>
/// <remarks>
/// Nothing here groups, filters or reads a phase: the caller hands over exactly the lines
/// that belong in one total, in the order they were played. Order matters once, for
/// <c>TeamId</c>, which is the club of the last line — the club she plays for now, when
/// the lines are a whole phase of hers. No lines sum to zeros and leave <c>TeamId</c> as
/// it was: a team page's Total for a phase the club has not played. The key columns
/// (season, phase, player) are the caller's to set.
/// </remarks>
public static class SeasonLineSums
{
    /// <summary>A new, untracked season batting line summing <paramref name="lines"/>.</summary>
    public static SeasonBattingLine Batting(IReadOnlyList<PublishedBattingLine> lines) =>
        Sum(new SeasonBattingLine { Team = lines[^1].Team }, lines);

    /// <summary>A new, untracked season pitching line summing <paramref name="lines"/>.</summary>
    public static SeasonPitchingLine Pitching(IReadOnlyList<PublishedPitchingLine> lines) =>
        Sum(new SeasonPitchingLine { Team = lines[^1].Team }, lines);

    /// <summary>A new, untracked season fielding line summing <paramref name="lines"/>.</summary>
    public static SeasonFieldingLine Fielding(IReadOnlyList<FieldingLine> lines) =>
        Sum(new SeasonFieldingLine { Team = lines[^1].Team }, lines);

    /// <summary>Overwrites every summed figure of <paramref name="season"/> from <paramref name="lines"/>.</summary>
    public static SeasonBattingLine Sum(SeasonBattingLine season, IReadOnlyList<PublishedBattingLine> lines)
    {
        season.TeamId = lines.Count > 0 ? lines[^1].TeamId : season.TeamId;
        season.Games = lines.Count;
        season.PlateAppearances = lines.Sum(l => l.PlateAppearances);
        season.AtBats = lines.Sum(l => l.AtBats);
        season.Runs = lines.Sum(l => l.Runs);
        season.Hits = lines.Sum(l => l.Hits);
        season.Doubles = lines.Sum(l => l.Doubles);
        season.Triples = lines.Sum(l => l.Triples);
        season.HomeRuns = lines.Sum(l => l.HomeRuns);
        season.RunsBattedIn = lines.Sum(l => l.RunsBattedIn);
        season.Walks = lines.Sum(l => l.Walks);
        season.HitByPitch = lines.Sum(l => l.HitByPitch);
        season.Strikeouts = lines.Sum(l => l.Strikeouts);
        season.StolenBases = lines.Sum(l => l.StolenBases);
        season.CaughtStealing = lines.Sum(l => l.CaughtStealing);
        season.SacrificeFlies = lines.Sum(l => l.SacrificeFlies);
        season.SacrificeHits = lines.Sum(l => l.SacrificeHits);
        season.HitIntoDoublePlays = lines.Sum(l => l.HitIntoDoublePlays);
        return season;
    }

    /// <summary>Overwrites every summed figure of <paramref name="season"/> from <paramref name="lines"/>.</summary>
    public static SeasonPitchingLine Sum(SeasonPitchingLine season, IReadOnlyList<PublishedPitchingLine> lines)
    {
        season.TeamId = lines.Count > 0 ? lines[^1].TeamId : season.TeamId;
        season.Games = lines.Count;
        season.Outs = lines.Sum(l => l.Outs);
        season.BattersFaced = lines.Sum(l => l.BattersFaced);
        season.Hits = lines.Sum(l => l.Hits);
        season.Runs = lines.Sum(l => l.Runs);
        season.EarnedRuns = lines.Sum(l => l.EarnedRuns);
        season.Walks = lines.Sum(l => l.Walks);
        season.HitByPitch = lines.Sum(l => l.HitByPitch);
        season.Strikeouts = lines.Sum(l => l.Strikeouts);
        season.HomeRuns = lines.Sum(l => l.HomeRuns);
        return season;
    }

    /// <summary>Overwrites every summed figure of <paramref name="season"/> from <paramref name="lines"/>.</summary>
    public static SeasonFieldingLine Sum(SeasonFieldingLine season, IReadOnlyList<FieldingLine> lines)
    {
        season.TeamId = lines.Count > 0 ? lines[^1].TeamId : season.TeamId;
        season.Positions = PositionsPlayed(lines);
        season.Games = lines.Count;
        season.Putouts = lines.Sum(l => l.Putouts);
        season.Assists = lines.Sum(l => l.Assists);
        season.Errors = lines.Sum(l => l.Errors);

        // These four are charged to every player involved rather than split between
        // them (api-recon caveat 38), so they do not sum across a team's players.
        // Down one player's own season they sum exactly like the rest.
        season.DoublePlays = lines.Sum(l => l.DoublePlays);
        season.StolenBasesAllowed = lines.Sum(l => l.StolenBasesAllowed);
        season.CaughtStealingBy = lines.Sum(l => l.CaughtStealingBy);
        season.PassedBalls = lines.Sum(l => l.PassedBalls);
        season.CatcherInterference = lines.Sum(l => l.CatcherInterference);
        return season;
    }

    /// <summary>
    /// Every position she played, most games first. The provider already slash-joins a
    /// player who moved during a game ("p/cf"), so the parts are split back out and
    /// counted individually — a pitcher who finished one game in centre reads "p/cf"
    /// rather than owning a single position of that name. Ties keep first-appearance
    /// order, which is chronological across games and the provider's own within one, so
    /// the common single-game case comes back out exactly as it went in.
    /// <para>
    /// Kept in the provider's lower case like <see cref="FieldingLine.Position"/> itself:
    /// a scorecard prints P/CF and <c>Display.PositionLabel</c> is where that happens.
    /// </para>
    /// </summary>
    private static string PositionsPlayed(IEnumerable<FieldingLine> lines) =>
        string.Join("/", lines
            .SelectMany(l => l.Position.Split('/', StringSplitOptions.RemoveEmptyEntries))
            .Select((position, index) => (Position: position, Index: index))
            .GroupBy(entry => entry.Position)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Min(entry => entry.Index))
            .Select(group => group.Key));
}
