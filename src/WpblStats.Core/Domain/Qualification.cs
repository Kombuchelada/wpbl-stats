namespace WpblStats.Core.Domain;

/// <summary>
/// Qualified-player thresholds for rate-stat leaderboards, at the conventional
/// per-team-game rates so they pro-rate to the WPBL's 30-game season: 3.1 plate
/// appearances and 1 inning pitched per game her team has completed.
///
/// <para>
/// That count used to be per player: a game the site could not prove came off her
/// denominator, because it had taken her numerator away and counting it would have raised
/// her bar for a failure of ours (#82). ADR-0011 publishes the league's figures for such a
/// line instead of publishing nothing, so no game is missing from a numerator and the bar
/// is the team's again for everybody (#171).
/// </para>
/// </summary>
public static class Qualification
{
    public const double PlateAppearancesPerTeamGame = 3.1;
    public const double InningsPerTeamGame = 1.0;

    /// <summary>
    /// The positive numerator is not pedantry: a team with no completed game yet is a bar
    /// of zero, and without this a pinch runner with no plate appearance to rank her on
    /// would clear it.
    /// </summary>
    public static bool BatterQualifies(int plateAppearances, int teamGames) =>
        plateAppearances > 0 && plateAppearances >= PlateAppearancesPerTeamGame * teamGames;

    public static bool PitcherQualifies(int outs, int teamGames) =>
        outs > 0 && outs / 3.0 >= InningsPerTeamGame * teamGames;
}
