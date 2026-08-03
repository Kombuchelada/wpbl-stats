namespace WpblStats.Core.Domain;

/// <summary>
/// Qualified-player thresholds for rate-stat leaderboards, at the conventional
/// per-team-game rates so they pro-rate to the WPBL's 30-game season: 3.1 plate
/// appearances and 1 inning pitched per game the player's team has completed.
/// </summary>
public static class Qualification
{
    public const double PlateAppearancesPerTeamGame = 3.1;
    public const double InningsPerTeamGame = 1.0;

    public static bool BatterQualifies(int plateAppearances, int teamGames) =>
        plateAppearances >= PlateAppearancesPerTeamGame * teamGames;

    public static bool PitcherQualifies(int outs, int teamGames) =>
        outs / 3.0 >= InningsPerTeamGame * teamGames;
}
