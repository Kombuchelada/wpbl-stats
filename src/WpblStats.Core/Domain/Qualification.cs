namespace WpblStats.Core.Domain;

/// <summary>
/// Qualified-player thresholds for rate-stat leaderboards, at the conventional
/// per-team-game rates so they pro-rate to the WPBL's 30-game season: 3.1 plate
/// appearances and 1 inning pitched per game the player is measured against.
///
/// The rates are the convention; the count they multiply is not. See
/// <see cref="GamesMeasuredAgainst"/> — it is the team's completed games only for a
/// player whose lines the site published in all of them.
/// </summary>
public static class Qualification
{
    public const double PlateAppearancesPerTeamGame = 3.1;
    public const double InningsPerTeamGame = 1.0;

    /// <summary>
    /// The games one player is measured against for one stat family: her team's completed
    /// games, less the games the site withheld her line of that family from (#82).
    ///
    /// A game she sat out still counts against her — the threshold is a statement about
    /// opportunity, and she had it. A game <em>we</em> could not prove is different: it
    /// takes her numerator away, so counting it in her denominator raises her bar for a
    /// failure of ours. Batting and pitching are asked separately, because withholding is
    /// per line and not per player: her batting may publish from a game her pitching did
    /// not.
    /// </summary>
    public static int GamesMeasuredAgainst(int teamGames, int withheldGames) =>
        Math.Max(0, teamGames - withheldGames);

    /// <summary>
    /// The positive numerator is not pedantry: a player can be measured against no games at
    /// all now that withheld ones come off, and a bar of zero would otherwise qualify a
    /// pinch runner with no plate appearance to rank her on.
    /// </summary>
    public static bool BatterQualifies(int plateAppearances, int gamesMeasuredAgainst) =>
        plateAppearances > 0 && plateAppearances >= PlateAppearancesPerTeamGame * gamesMeasuredAgainst;

    public static bool PitcherQualifies(int outs, int gamesMeasuredAgainst) =>
        outs > 0 && outs / 3.0 >= InningsPerTeamGame * gamesMeasuredAgainst;
}
