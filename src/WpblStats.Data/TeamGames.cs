using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

public static class TeamGames
{
    /// <summary>
    /// Final, counts-in-standings games completed per team id, within one phase — the
    /// denominator for qualified-player thresholds (<see cref="Qualification"/>).
    /// </summary>
    /// <remarks>
    /// The phase is what freezes the bar (ADR-0012, issue #214). Every caller today names
    /// the regular season, so on the sixth of September this count stops moving and the
    /// leaderboards it pro-rates settle with it: a player who qualified in September still
    /// qualifies in October without batting again. Left phase-blind it does two wrong
    /// things at once, and the second is the worse one. A postseason game going final
    /// raises the bar under a completed regular season, dropping a one-inning reliever off
    /// a board she has finished earning her place on; and it raises it only for the clubs
    /// still playing, so a woman eliminated in the semi-finals is measured against a
    /// shorter year than a woman whose club went to the Championship. That is a board that
    /// rewards surviving, which is not what a rate stat is for.
    /// <para>
    /// A required parameter and not a default, for the reason
    /// <see cref="LeagueFigures.BehindSeasonsAsync"/> gives (issue #213): a denominator
    /// whose phase went unstated is exactly the unanswered question ADR-0012 exists to
    /// make impossible. There is no postseason leaderboard for the other value to serve
    /// yet — at most eight games and possibly two, and a rate-stat board over two ranks
    /// whoever got hot — but a bar is meaningless without saying which games it counts,
    /// and the caller that comes with the bracket should have to say so too.
    /// </para>
    /// <para>
    /// Phase filters in the database and the rest does not, which is the same split
    /// <c>SeasonAggregator</c> lives with: <see cref="Game.CountsTowardSeasonTotals"/> is a
    /// computed property over a provider status string and has no SQL translation, so the
    /// rows still come back and are counted here.
    /// </para>
    /// </remarks>
    public static async Task<Dictionary<int, int>> CountAsync(
        WpblDbContext db, GamePhase phase, CancellationToken cancellationToken = default)
    {
        var games = await db.Games.AsNoTracking()
            .Where(g => g.Phase == phase)
            .ToListAsync(cancellationToken);
        var counts = new Dictionary<int, int>();
        foreach (var game in games.Where(g => g.CountsTowardSeasonTotals))
        {
            counts[game.HomeTeamId] = counts.GetValueOrDefault(game.HomeTeamId) + 1;
            counts[game.AwayTeamId] = counts.GetValueOrDefault(game.AwayTeamId) + 1;
        }

        return counts;
    }
}
