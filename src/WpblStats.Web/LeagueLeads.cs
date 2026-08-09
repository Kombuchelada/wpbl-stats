using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Derived;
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
    private readonly QualifyingGames _battingGames;
    private readonly QualifyingGames _pitchingGames;

    private LeagueLeads(
        IReadOnlyList<SeasonBattingLine> batting,
        IReadOnlyList<SeasonPitchingLine> pitching,
        QualifyingGames battingGames,
        QualifyingGames pitchingGames)
    {
        _batting = batting;
        _pitching = pitching;
        _battingGames = battingGames;
        _pitchingGames = pitchingGames;
        _qualifiedBatting = batting.Where(battingGames.Qualifies).ToList();
        _qualifiedPitching = pitching.Where(pitchingGames.Qualifies).ToList();
    }

    public static async Task<LeagueLeads> ComputeAsync(WpblDbContext db, int seasonId)
    {
        var teamGames = await TeamGames.CountAsync(db);
        return new LeagueLeads(
            await db.SeasonBattingLines.AsNoTracking().Where(l => l.SeasonId == seasonId).ToListAsync(),
            await db.SeasonPitchingLines.AsNoTracking().Where(l => l.SeasonId == seasonId).ToListAsync(),
            QualifyingGames.From(
                teamGames, await WithheldLines.ForSeasonAsync(db, seasonId, StatFamily.Batting), StatFamily.Batting),
            QualifyingGames.From(
                teamGames, await WithheldLines.ForSeasonAsync(db, seasonId, StatFamily.Pitching), StatFamily.Pitching));
    }

    public bool LeadsBatting(SeasonBattingLine line, Func<SeasonBattingLine, int> stat) =>
        stat(line) > 0 && _batting.All(other => stat(other) <= stat(line));

    public bool LeadsQualifiedBatting(SeasonBattingLine line, Func<SeasonBattingLine, double?> stat) =>
        stat(line) > 0
        && _battingGames.Qualifies(line)
        && _qualifiedBatting.All(other => (stat(other) ?? double.MinValue) <= stat(line));

    public bool LeadsPitching(SeasonPitchingLine line, Func<SeasonPitchingLine, int> stat) =>
        stat(line) > 0 && _pitching.All(other => stat(other) <= stat(line));

    /// <summary>ERA/WHIP-shaped leads: the lowest qualified value, zero included.</summary>
    public bool LeadsQualifiedPitchingLow(SeasonPitchingLine line, Func<SeasonPitchingLine, double?> stat) =>
        stat(line) is not null
        && _pitchingGames.Qualifies(line)
        && _qualifiedPitching.All(other => (stat(other) ?? double.MaxValue) >= stat(line));
}
