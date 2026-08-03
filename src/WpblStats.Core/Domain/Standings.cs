namespace WpblStats.Core.Domain;

/// <summary>
/// Computes the standings for one season's teams and games. Only final games flagged
/// by the provider as counting toward standings contribute; in-progress and scheduled
/// games are excluded. Games must have their team navigations loaded.
/// </summary>
public static class Standings
{
    public static IReadOnlyList<StandingsRow> Compute(IEnumerable<Team> teams, IEnumerable<Game> games)
    {
        var tallies = teams.ToDictionary(t => t.ProviderId, t => new Tally { Team = t });

        foreach (var game in games)
        {
            if (!(game.CountsInStandings && GameStatus.IsFinal(game.Status)))
                continue;

            var home = tallies[game.HomeTeam!.ProviderId];
            var away = tallies[game.AwayTeam!.ProviderId];

            home.RunDifferential += game.HomeScore - game.AwayScore;
            away.RunDifferential += game.AwayScore - game.HomeScore;

            if (game.HomeScore > game.AwayScore)
            {
                home.Wins++;
                away.Losses++;
            }
            else if (game.AwayScore > game.HomeScore)
            {
                away.Wins++;
                home.Losses++;
            }
        }

        // Order by record (equivalently games back), then run differential, then name
        // for a stable table. Games back is measured against that leader.
        var ordered = tallies.Values
            .OrderByDescending(t => t.Wins - t.Losses)
            .ThenByDescending(t => t.RunDifferential)
            .ThenBy(t => t.Team.Name, StringComparer.Ordinal)
            .ThenBy(t => t.Team.ProviderId, StringComparer.Ordinal)
            .ToList();

        if (ordered.Count == 0)
            return [];

        var leader = ordered[0];
        return ordered
            .Select(t => new StandingsRow
            {
                Team = t.Team,
                Wins = t.Wins,
                Losses = t.Losses,
                GamesBack = ((leader.Wins - t.Wins) + (t.Losses - leader.Losses)) / 2.0,
                RunDifferential = t.RunDifferential,
            })
            .ToList();
    }

    private sealed class Tally
    {
        public required Team Team { get; init; }
        public int Wins { get; set; }
        public int Losses { get; set; }
        public int RunDifferential { get; set; }
    }
}
