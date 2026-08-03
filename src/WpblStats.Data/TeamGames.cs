using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

public static class TeamGames
{
    /// <summary>
    /// Final, counts-in-standings games completed per team id — the denominator for
    /// qualified-player thresholds (<see cref="Qualification"/>).
    /// </summary>
    public static async Task<Dictionary<int, int>> CountAsync(
        WpblDbContext db, CancellationToken cancellationToken = default)
    {
        var games = await db.Games.AsNoTracking().ToListAsync(cancellationToken);
        var counts = new Dictionary<int, int>();
        foreach (var game in games.Where(g => g.CountsInStandings && GameStatus.IsFinal(g.Status)))
        {
            counts[game.HomeTeamId] = counts.GetValueOrDefault(game.HomeTeamId) + 1;
            counts[game.AwayTeamId] = counts.GetValueOrDefault(game.AwayTeamId) + 1;
        }

        return counts;
    }
}
