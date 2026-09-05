using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;
using WpblStats.Data;

namespace WpblStats.Web;

/// <summary>
/// Season-scoped league-leading values, Baseball-Reference style: a bold stat on a
/// player page means she leads (or ties for the lead of) the league. Counting-stat
/// leads run over all players, but a lead of zero is no lead at all (an all-zero
/// column has no leader); rate-stat leads run over qualified players only, matching
/// the leaderboards, and for ERA and WHIP the <em>lowest</em> value leads.
/// </summary>
public sealed class LeagueLeads
{
    private readonly IReadOnlyList<SeasonBattingLine> _batting;
    private readonly IReadOnlyList<SeasonBattingLine> _qualifiedBatting;
    private readonly IReadOnlyList<SeasonPitchingLine> _pitching;
    private readonly IReadOnlyList<SeasonPitchingLine> _qualifiedPitching;

    /// <summary>
    /// The bar every rate-stat lead is measured against: each team's completed games. One
    /// dictionary and not one per family since #171 — the two families were asked
    /// separately when a withheld line came off a player's denominator, and nothing comes
    /// off it now (ADR-0011).
    /// </summary>
    private readonly IReadOnlyDictionary<int, int> _teamGames;

    private LeagueLeads(
        IReadOnlyList<SeasonBattingLine> batting,
        IReadOnlyList<SeasonPitchingLine> pitching,
        IReadOnlyDictionary<int, int> teamGames)
    {
        _batting = batting;
        _pitching = pitching;
        _teamGames = teamGames;
        _qualifiedBatting = batting.Where(Qualifies).ToList();
        _qualifiedPitching = pitching.Where(Qualifies).ToList();
    }

    /// <summary>
    /// The leads for one season, over one phase. Phase is named rather than defaulted for
    /// the reason it is in the aggregate key at all (ADR-0012, issue #213): a bold figure
    /// on a player page means she leads the league, and leading the league is a claim
    /// about a set of totals that all cover the same set of games. Comparing a
    /// regular-season line against a field that included postseason ones would bold the
    /// wrong woman and say nothing about why.
    /// </summary>
    public static async Task<LeagueLeads> ComputeAsync(WpblDbContext db, int seasonId, GamePhase phase) =>
        new(await db.SeasonBattingLines.AsNoTracking()
                .Where(l => l.SeasonId == seasonId && l.Phase == phase).ToListAsync(),
            await db.SeasonPitchingLines.AsNoTracking()
                .Where(l => l.SeasonId == seasonId && l.Phase == phase).ToListAsync(),
            await TeamGames.CountAsync(db, phase));

    private bool Qualifies(SeasonBattingLine line) =>
        Qualification.BatterQualifies(line.PlateAppearances, _teamGames.GetValueOrDefault(line.TeamId));

    private bool Qualifies(SeasonPitchingLine line) =>
        Qualification.PitcherQualifies(line.Outs, _teamGames.GetValueOrDefault(line.TeamId));

    public bool LeadsBatting(SeasonBattingLine line, Func<SeasonBattingLine, int> stat) =>
        stat(line) > 0 && _batting.All(other => stat(other) <= stat(line));

    public bool LeadsQualifiedBatting(SeasonBattingLine line, Func<SeasonBattingLine, double?> stat) =>
        stat(line) > 0
        && Qualifies(line)
        && _qualifiedBatting.All(other => (stat(other) ?? double.MinValue) <= stat(line));

    public bool LeadsPitching(SeasonPitchingLine line, Func<SeasonPitchingLine, int> stat) =>
        stat(line) > 0 && _pitching.All(other => stat(other) <= stat(line));

    /// <summary>ERA/WHIP-shaped leads: the lowest qualified value, zero included.</summary>
    public bool LeadsQualifiedPitchingLow(SeasonPitchingLine line, Func<SeasonPitchingLine, double?> stat) =>
        stat(line) is not null
        && Qualifies(line)
        && _qualifiedPitching.All(other => (stat(other) ?? double.MaxValue) >= stat(line));
}
