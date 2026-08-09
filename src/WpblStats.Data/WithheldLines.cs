using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Derived;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

/// <summary>
/// The games a stat line was withheld from (CONTEXT.md, "Withheld line"). The atom is one
/// player's batting or pitching in one game, and the test is a subtraction we already
/// store: <c>BattingLines</c> and <c>PitchingLines</c> hold the provider's official lines
/// and are written for every snapshot, while the derived lines beside them hold only what
/// reconciled. A player with an official line for a final game and no derived one beside
/// it is a line the site could not prove.
///
/// It exists as a module rather than a query on each page because of the two conditions
/// that subtraction needs and no page would think to add — the game has to be one a
/// season total is built from, and the official line has to say she did something. Both
/// are below, in one place, which is the point (#80, #81).
/// </summary>
public static class WithheldLines
{
    /// <summary>
    /// The final games in a season where this player has an official line of the given
    /// family and no derived one, oldest first. Their teams are not loaded — a caller that
    /// names the opponent rather than counting the games has to ask for them.
    /// </summary>
    public static async Task<IReadOnlyList<Game>> ForPlayerAsync(
        WpblDbContext db,
        int playerId,
        int seasonId,
        StatFamily family,
        CancellationToken cancellationToken = default)
    {
        // Which pair of tables holds the family, asked once: the rest of the method is one
        // subtraction, and the fork is only about where its two sides come from.
        var (official, derived) = family == StatFamily.Batting
            ? (await OfficialBattingGamesAsync(db, playerId, cancellationToken),
                await GameIdsAsync(
                    db.DerivedBattingLines.Where(l => l.PlayerId == playerId).Select(l => l.GameId),
                    cancellationToken))
            : (await OfficialPitchingGamesAsync(db, playerId, cancellationToken),
                await GameIdsAsync(
                    db.DerivedPitchingLines.Where(l => l.PlayerId == playerId).Select(l => l.GameId),
                    cancellationToken));

        official.ExceptWith(derived);
        if (official.Count == 0)
            return [];

        var games = await db.Games.AsNoTracking()
            .Where(g => g.SeasonId == seasonId && official.Contains(g.Id))
            .OrderBy(g => g.ScheduledStart)
            .ToListAsync(cancellationToken);

        // The gate this module exists for. Official lines are written before a game is
        // reconciled and go on being rewritten while it is played, so every game in
        // progress has an official line and no derived one — and reads as withheld
        // without this. Same predicate TeamGames counts by: what a season total is built
        // from is what a season total can be short of.
        return games.Where(g => g.CountsInStandings && GameStatus.IsFinal(g.Status)).ToList();
    }

    /// <summary>
    /// Only the games her official batting line says she did something in. A substitute
    /// who entered and never completed a plate appearance still gets an explicitly
    /// all-zero official line (api-recon caveat 26) and derives none, so without this the
    /// subtraction finds her in every game she sat through — and nothing was withheld
    /// from her there, because there was nothing to withhold. "Did something" is measured
    /// in the six counting stats the official line stores, which is all we hold.
    /// </summary>
    private static async Task<HashSet<int>> OfficialBattingGamesAsync(
        WpblDbContext db, int playerId, CancellationToken cancellationToken) =>
        await GameIdsAsync(
            db.BattingLines
                .Where(l => l.PlayerId == playerId)
                .Where(l => l.AtBats + l.Runs + l.Hits + l.RunsBattedIn + l.Walks + l.Strikeouts > 0)
                .Select(l => l.GameId),
            cancellationToken);

    /// <summary>
    /// The pitching counterpart. Innings are the provider's thirds-notation string rather
    /// than a number, so the emptiness test happens here rather than in the query.
    /// </summary>
    private static async Task<HashSet<int>> OfficialPitchingGamesAsync(
        WpblDbContext db, int playerId, CancellationToken cancellationToken)
    {
        var lines = await db.PitchingLines.AsNoTracking()
            .Where(l => l.PlayerId == playerId)
            .ToListAsync(cancellationToken);

        return lines
            .Where(l => Innings.ToOuts(l.InningsPitched)
                + l.Hits + l.Runs + l.EarnedRuns + l.Walks + l.Strikeouts > 0)
            .Select(l => l.GameId)
            .ToHashSet();
    }

    private static async Task<HashSet<int>> GameIdsAsync(
        IQueryable<int> gameIds, CancellationToken cancellationToken) =>
        (await gameIds.ToListAsync(cancellationToken)).ToHashSet();
}
