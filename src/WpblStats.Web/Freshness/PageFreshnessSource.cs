using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;
using WpblStats.Data;

namespace WpblStats.Web.Freshness;

/// <summary>
/// Answers <see cref="PageFreshness"/> for a request path by reading the domain state
/// behind it.
/// </summary>
/// <remarks>
/// The queries are the only reason this is separate from <see cref="PageFreshness"/>: the
/// rule stays pure and testable there, and the reading of the database lives here.
/// </remarks>
public sealed class PageFreshnessSource(WpblDbContext db)
{
    /// <summary>
    /// The freshness of the page at <paramref name="path"/>, or null if this site declares
    /// none for it — an unrecognised path, or a subject that does not exist, whose page is
    /// a 404 and not ours to give a lifetime to.
    /// </summary>
    public async Task<PageFreshness?> ForAsync(PathString path, CancellationToken cancellationToken)
    {
        var subject = PageSubject.Of(path);
        switch (subject.Kind)
        {
            case PageSubjectKind.None:
                return null;

            case PageSubjectKind.Copy:
                return PageFreshness.Of(subject, default);

            case PageSubjectKind.Game:
            {
                var game = await db.Games.AsNoTracking()
                    .Where(g => g.ProviderId == subject.ProviderId)
                    .Select(g => new { g.SeasonId, g.Status, Quarantined = g.QuarantineReasons.Count > 0 })
                    .SingleOrDefaultAsync(cancellationToken);
                if (game is null)
                    return null;

                return PageFreshness.Of(subject, new SettlementState(
                    SubjectSettled: Settlement.IsSettled(game.Status, game.Quarantined),
                    SeasonSettled: await AllSettledAsync(
                        db.Games.Where(g => g.SeasonId == game.SeasonId), cancellationToken)));
            }

            case PageSubjectKind.Team:
            {
                // The team's latest season row, which is the season the page renders.
                var team = await db.Teams.AsNoTracking()
                    .Where(t => t.ProviderId == subject.ProviderId)
                    .OrderByDescending(t => t.SeasonId)
                    .Select(t => new { t.Id, t.SeasonId })
                    .FirstOrDefaultAsync(cancellationToken);
                if (team is null)
                    return null;

                var seasonSettled = await AllSettledAsync(
                    db.Games.Where(g => g.SeasonId == team.SeasonId), cancellationToken);

                // A settled season settles every team in it, so the second query is only
                // worth running while the season is still being played.
                var teamSettled = seasonSettled || await AllSettledAsync(
                    db.Games.Where(g => g.HomeTeamId == team.Id || g.AwayTeamId == team.Id),
                    cancellationToken);

                return PageFreshness.Of(subject, new SettlementState(teamSettled, seasonSettled));
            }

            case PageSubjectKind.Player:
            case PageSubjectKind.League:
            {
                // Every game the site holds, not one season's: the home page's schedule is
                // unfiltered, and a leaderboard aggregates whatever seasons are loaded. For
                // a player the same answer serves both halves of her rule — her own games
                // are a subset of these, so once they are all settled hers are, and while
                // any of them is not, the league-lead marks her page carries are live
                // whatever her team has done.
                var settled = await AllSettledAsync(db.Games, cancellationToken);
                return PageFreshness.Of(subject, new SettlementState(settled, settled));
            }

            default:
                return null;
        }
    }

    /// <summary>
    /// Whether every game in <paramref name="games"/> is settled. A set with no games in it
    /// is not: an empty database is a site that has read nothing yet, not a league that has
    /// finished.
    /// </summary>
    private static async Task<bool> AllSettledAsync(
        IQueryable<Game> games, CancellationToken cancellationToken)
    {
        // Superseded entries are excluded because they are not games — nothing renders
        // them, and the game that was actually played is in the same set (ADR-0006).
        //
        // The statuses come back rather than being filtered in SQL so that settledness is
        // decided by the one predicate that defines it, in Settlement. A season is around
        // forty rows of two small columns, and this runs behind the output cache.
        var statuses = await games.AsNoTracking()
            .Where(g => g.SupersededByGameId == null)
            .Select(g => new { g.Status, Quarantined = g.QuarantineReasons.Count > 0 })
            .ToListAsync(cancellationToken);

        return statuses.Count > 0 && statuses.All(g => Settlement.IsSettled(g.Status, g.Quarantined));
    }
}
