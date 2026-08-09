using WpblStats.Core.Derived;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

/// <summary>
/// The denominator every qualified-player threshold on the site is measured against, for
/// one stat family: <see cref="TeamGames"/> for the team, less the games this player's line
/// of that family was withheld from (<see cref="Qualification.GamesMeasuredAgainst"/>, #82).
///
/// It exists so no surface computes that subtraction itself. A page that filtered on
/// <c>Qualification.BatterQualifies(pa, teamGames[teamId])</c> was correct until the site
/// started withholding lines, and silently wrong afterwards — the mistake looks exactly
/// like the right answer. Ask this instead: it holds both halves and will not let the
/// wrong family's withholding be applied to a line.
/// </summary>
public sealed class QualifyingGames
{
    private readonly IReadOnlyDictionary<int, int> _teamGames;
    private readonly WithheldSeason _withheld;

    private QualifyingGames(IReadOnlyDictionary<int, int> teamGames, WithheldSeason withheld)
    {
        _teamGames = teamGames;
        _withheld = withheld;
    }

    /// <summary>
    /// The family is the withheld season's own, not a third argument: every caller here
    /// loads that season anyway, to mark the rows it shortens, and a caller that had to
    /// name the family again could name the wrong one.
    /// </summary>
    public static QualifyingGames From(IReadOnlyDictionary<int, int> teamGames, WithheldSeason withheld) =>
        new(teamGames, withheld);

    /// <summary>
    /// The games this player is measured against. Zero is possible and means every game her
    /// team completed is one the site could not prove her in — a bar of zero, which is the
    /// honest answer when we have withheld the whole of her opportunity.
    /// </summary>
    public int For(int playerId, int teamId) =>
        Qualification.GamesMeasuredAgainst(
            _teamGames.GetValueOrDefault(teamId), _withheld.ForPlayer(playerId).Count);

    public bool Qualifies(SeasonBattingLine line)
    {
        RequireFamily(StatFamily.Batting);
        return Qualification.BatterQualifies(line.PlateAppearances, For(line.PlayerId, line.TeamId));
    }

    public bool Qualifies(SeasonPitchingLine line)
    {
        RequireFamily(StatFamily.Pitching);
        return Qualification.PitcherQualifies(line.Outs, For(line.PlayerId, line.TeamId));
    }

    /// <summary>
    /// Batting withholding says nothing about a pitching bar, and the wrong one would still
    /// produce a plausible number, so the mismatch is refused rather than absorbed.
    /// </summary>
    private void RequireFamily(StatFamily family)
    {
        if (_withheld.Family != family)
            throw new InvalidOperationException(
                $"These qualifying games were built from {_withheld.Family} withholding, not {family}.");
    }
}
