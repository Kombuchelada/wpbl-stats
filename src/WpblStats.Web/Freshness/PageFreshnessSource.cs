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
                var game = await Settledness(db.Games.Where(g => g.ProviderId == subject.ProviderId))
                    .SingleOrDefaultAsync(cancellationToken);
                if (game is null)
                    return null;

                return PageFreshness.Of(subject, new SettlementState(
                    SubjectSettled: game.Settled,
                    SeasonSettled: await AllSettledAsync(
                        db.Games.Where(g => g.SeasonId == game.SeasonId), cancellationToken)));
            }

            case PageSubjectKind.Team:
            {
                // The club's rows under both of its ids (#235), and the year the page renders
                // from them — chosen by PageYear from the club's games, as the page chooses.
                var club = await db.Teams.AsNoTracking()
                    .Where(t => t.CanonicalProviderId == subject.ProviderId)
                    .Select(t => t.Id)
                    .ToListAsync(cancellationToken);
                if (club.Count == 0)
                    return null;

                var clubGames = db.Games.Where(g => club.Contains(g.HomeTeamId) || club.Contains(g.AwayTeamId));
                var held = await clubGames.AsNoTracking()
                    .Where(g => g.SupersededByGameId == null)
                    .Select(g => new { g.SeasonId, g.Phase })
                    .Distinct()
                    .ToListAsync(cancellationToken);
                var seasonIds = PageYear.Of(held.Select(h => (h.SeasonId, h.Phase))).SeasonIds;

                // Every season the page shows, which is two once the postseason is on it: a
                // regular season played out settles nothing while Series A is still to come.
                var seasonSettled = await AllSettledAsync(
                    db.Games.Where(g => seasonIds.Contains(g.SeasonId)), cancellationToken);

                // A settled season settles every team in it, so the second query is only
                // worth running while the season is still being played.
                var teamSettled = seasonSettled || await AllSettledAsync(
                    clubGames.Where(g => seasonIds.Contains(g.SeasonId)), cancellationToken);

                return PageFreshness.Of(subject, new SettlementState(teamSettled, seasonSettled));
            }

            case PageSubjectKind.Player:
            case PageSubjectKind.League:
            {
                // Every game the site holds, not one season's: the home page's schedule is
                // unfiltered, and a leaderboard aggregates whatever seasons are loaded. For
                // a player the same answer serves both halves of her rule — her own games,
                // under every id the feed minted her (#227), are a subset of these and are
                // never asked about by id, so once they are all settled hers are, and while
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
        var settledness = await Settledness(games).ToListAsync(cancellationToken);

        return settledness.Count > 0 && settledness.All(game => game.Settled);
    }

    /// <summary>
    /// Each game's settledness, decided in memory so that the one predicate defining it
    /// decides it. A season is around forty rows of four small columns, and this runs
    /// behind the output cache.
    /// </summary>
    /// <remarks>
    /// Superseded entries are excluded because they are not games — nothing renders them,
    /// and the game that was actually played is in the same set (ADR-0006).
    /// </remarks>
    private static IQueryable<GameSettledness> Settledness(IQueryable<Game> games) =>
        games.AsNoTracking()
            .Where(g => g.SupersededByGameId == null)
            .Select(g => new GameSettledness(
                g.Status,
                g.IsSuspended,
                g.BoxscoreSnapshotKey != null,
                g.SeasonId));

    /// <param name="BoxscoreRead">
    /// Whether the site holds this game's box score. Settledness is a claim about the
    /// league's business being finished (CONTEXT.md) and says nothing about the site having
    /// finished reading — but a page's freshness is about the page, and the schedule index
    /// turns a game Final on its own clock, minutes to hours before the box score behind it
    /// is ingested (ADR-0003). Without this, an empty box score would be declared settled.
    /// </param>
    private sealed record GameSettledness(
        string Status, bool Suspended, bool BoxscoreRead, int SeasonId)
    {
        public bool Settled => BoxscoreRead && Settlement.IsSettled(Status, Suspended);
    }
}
