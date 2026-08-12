using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Curation;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

/// <summary>
/// Runs <see cref="SupersededEntries"/> against the database — the plumbing either side of
/// the rule, which itself knows nothing about EF.
/// </summary>
public static class SupersededEntryResolver
{
    /// <summary>
    /// Recomputes the mapping over the games an ingestor is holding and stages the result on
    /// the change tracker. Called at the end of each ingestor that writes the inputs, before
    /// the data-version bump, so a change to the mapping participates in the same version
    /// signal as everything else.
    /// </summary>
    /// <param name="games">
    /// The ingestor's own set, which is where the games have to come from rather than a
    /// fresh query: rows it has added but not yet saved are invisible to a query, and the
    /// first snapshot of a season is nothing but those.
    /// </param>
    public static async Task StageAsync(
        WpblDbContext db, IReadOnlyCollection<Game> games, CancellationToken cancellationToken)
    {
        SupersededEntries.Resolve(games, await GamesCarryingStatsAsync(db, cancellationToken));
    }

    /// <summary>
    /// Recomputes the mapping over everything stored, then bumps and saves. This is the pass
    /// the ingest job runs at startup: replaying the ledger does not backfill a column
    /// (issue #72), so without it a deploy that adds one would sit with it null until the
    /// next games-index snapshot happened to arrive.
    /// </summary>
    /// <returns>How many entries are superseded once the pass has run.</returns>
    public static async Task<int> RunAsync(WpblDbContext db, CancellationToken cancellationToken)
    {
        var games = await db.Games.ToListAsync(cancellationToken);

        SupersededEntries.Resolve(games, await GamesCarryingStatsAsync(db, cancellationToken));

        await DataVersions.BumpIfChangedAsync(db, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return games.Count(game => game.IsSuperseded);
    }

    /// <summary>
    /// Ids of the games holding a stat line of any kind — the provider's own lines as well as
    /// the derived ones. Broader than the rule strictly needs, because the guard it feeds is
    /// there to refuse to hide anything that has produced a number, and which table the
    /// number sits in is not the point.
    /// </summary>
    private static async Task<IReadOnlySet<int>> GamesCarryingStatsAsync(
        WpblDbContext db, CancellationToken cancellationToken)
    {
        var ids = await db.Games.AsNoTracking()
            .Where(game =>
                db.BattingLines.Any(line => line.GameId == game.Id) ||
                db.PitchingLines.Any(line => line.GameId == game.Id) ||
                db.DerivedBattingLines.Any(line => line.GameId == game.Id) ||
                db.DerivedPitchingLines.Any(line => line.GameId == game.Id))
            .Select(game => game.Id)
            .ToListAsync(cancellationToken);

        return ids.ToHashSet();
    }
}
