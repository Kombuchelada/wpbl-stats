namespace WpblStats.Core.Domain;

/// <summary>A team's line in the standings.</summary>
public sealed class StandingsRow
{
    public required Team Team { get; init; }
    public required int Wins { get; init; }
    public required int Losses { get; init; }
    public required double GamesBack { get; init; }
    public required int RunDifferential { get; init; }

    public double WinningPercentage =>
        Wins + Losses == 0 ? 0 : (double)Wins / (Wins + Losses);
}
