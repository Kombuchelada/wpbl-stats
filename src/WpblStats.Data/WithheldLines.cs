using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Derived;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

/// <summary>
/// One stat line the site holds back: whose it is, which game it belongs to, and which of
/// her two lines it was. <see cref="Player"/> is loaded only by the callers that name her.
/// </summary>
public sealed record WithheldLine
{
    public required Game Game { get; init; }
    public required int PlayerId { get; init; }
    public required int TeamId { get; init; }
    public required StatFamily Family { get; init; }

    /// <summary>Null unless the caller asked for names — see <see cref="WithheldLines.ForGamesAsync"/>.</summary>
    public Player? Player { get; init; }

    /// <summary>The distinct games a set of withheld lines came from, oldest first.</summary>
    public static IReadOnlyList<Game> Games(IEnumerable<WithheldLine> lines) =>
        lines.Select(l => l.Game).DistinctBy(g => g.Id).OrderBy(g => g.ScheduledStart).ToList();
}

/// <summary>
/// Every withheld line of one family across a season, indexed for the surfaces built from
/// season totals. They each need a different slice of the same subtraction — a leaderboard
/// row wants one player, a team table wants one team, the board's footnote wants the count
/// of players it cannot show at all — so the subtraction runs once and is asked afterwards.
/// </summary>
public sealed class WithheldSeason
{
    private readonly ILookup<int, WithheldLine> _byPlayer;
    private readonly ILookup<int, WithheldLine> _byTeam;

    internal WithheldSeason(StatFamily family, IReadOnlyList<WithheldLine> lines)
    {
        Family = family;
        Lines = lines;
        _byPlayer = lines.ToLookup(l => l.PlayerId);
        _byTeam = lines.ToLookup(l => l.TeamId);
    }

    /// <summary>
    /// Which of a player's two lines this is the withholding of. Carried rather than left to
    /// the caller to remember, because an empty set of lines cannot say it and the two
    /// families answer different questions about the same player.
    /// </summary>
    public StatFamily Family { get; }

    /// <summary>Nothing withheld — what a page holds before it has asked, and answers with.</summary>
    public static WithheldSeason None(StatFamily family) => new(family, []);

    /// <summary>Every withheld line of the family, oldest game first.</summary>
    public IReadOnlyList<WithheldLine> Lines { get; }

    /// <summary>The players holding at least one back — the size of the disclosure, not of the hole.</summary>
    public IReadOnlyCollection<int> PlayerIds => _byPlayer.Select(group => group.Key).ToList();

    /// <summary>The games this player's season line of the family is short, oldest first.</summary>
    public IReadOnlyList<Game> ForPlayer(int playerId) =>
        WithheldLine.Games(_byPlayer[playerId]);

    /// <summary>
    /// The lines missing from a team's totals. A team table sums lines rather than games,
    /// so this counts lines: two players withheld from one game is two holes in it.
    /// </summary>
    public IReadOnlyList<WithheldLine> ForTeam(int teamId) => _byTeam[teamId].ToList();
}

/// <summary>
/// The games a stat line was withheld from (CONTEXT.md, "Withheld line"). The atom is one
/// player's batting or pitching in one game, and the test is a subtraction we already
/// store: <c>BattingLines</c> and <c>PitchingLines</c> hold the provider's official lines
/// and are written for every snapshot, while the published lines beside them hold what the
/// site actually stands behind. A player with an official line for a final game and
/// nothing published beside it is a line no reader is being shown.
///
/// It exists as a module rather than a query on each page because of the two conditions
/// that subtraction needs and no page would think to add — the game has to be one a
/// season total is built from, and the official line has to say she did something. Both
/// are below, in one place, which is the point (#80, #81).
///
/// <para>
/// <strong>Under ADR-0011 this finds nothing, and that is the intended state.</strong> The
/// subtraction used to run against the <em>derived</em> lines, so it named every line a
/// derivation could not prove; those lines now publish the league's own figures instead of
/// publishing nothing, and a published row exists wherever the official line says she did
/// something. Pointing it at the published tables is what makes every surface built on it
/// go quiet at once — the season notes, the leaderboard markers, and
/// <see cref="QualifyingGames"/>, whose bar would otherwise still be discounted for games
/// that now count in the numerator above it. The module and its callers are left standing
/// for issue #170 to replace with page-level disclosure and issue #171 to remove.
/// </para>
/// </summary>
public static class WithheldLines
{
    /// <summary>
    /// The lines this player is short in a season: an official line of the given family
    /// for a final game, and no derived one beside it. Oldest first, with the game's teams
    /// loaded and the team she played it for — a game log names the opponent of the row it
    /// is standing in for, and her season line cannot say who that was for a game she
    /// played for someone else.
    /// </summary>
    public static async Task<IReadOnlyList<WithheldLine>> ForPlayerAsync(
        WpblDbContext db,
        int playerId,
        int seasonId,
        StatFamily family,
        CancellationToken cancellationToken = default)
    {
        var games = await CountedGamesAsync(db, [seasonId], cancellationToken);
        return await LinesAsync(db, games, family, playerId, cancellationToken);
    }

    /// <summary>
    /// Every withheld line of one family across a season — what the leaderboards, the team
    /// tables and the home page's leaders strip are each a different view of.
    /// </summary>
    public static Task<WithheldSeason> ForSeasonAsync(
        WpblDbContext db,
        int seasonId,
        StatFamily family,
        CancellationToken cancellationToken = default) =>
        ForSeasonsAsync(db, [seasonId], family, cancellationToken);

    /// <summary>
    /// The same across several seasons at once, for the surfaces that are not scoped to
    /// one: the leaderboards render every season line the site holds, so a disclosure
    /// scoped to the newest season would quietly say nothing about the older rows beside it.
    /// </summary>
    public static async Task<WithheldSeason> ForSeasonsAsync(
        WpblDbContext db,
        IEnumerable<int> seasonIds,
        StatFamily family,
        CancellationToken cancellationToken = default)
    {
        var games = await CountedGamesAsync(db, seasonIds.ToList(), cancellationToken);
        return new WithheldSeason(family, await LinesAsync(db, games, family, playerId: null, cancellationToken));
    }

    /// <summary>
    /// Both families' withheld lines across the given games, with the players loaded:
    /// <c>/quarantine</c> is the one surface that names them, because it is the one that
    /// answers a reader who came looking for a particular player's missing numbers.
    ///
    /// The finality gate is applied here rather than trusted from the caller — a game
    /// still being played carries official lines and no derived ones, and would otherwise
    /// read as though every line in it had been held back.
    /// </summary>
    public static async Task<IReadOnlyList<WithheldLine>> ForGamesAsync(
        WpblDbContext db,
        IEnumerable<Game> games,
        CancellationToken cancellationToken = default)
    {
        var counted = games.Where(Counts).ToList();
        var lines = await LinesAsync(db, counted, StatFamily.Batting, playerId: null, cancellationToken);
        lines = [.. lines, .. await LinesAsync(db, counted, StatFamily.Pitching, playerId: null, cancellationToken)];

        var playerIds = lines.Select(l => l.PlayerId).Distinct().ToList();
        var players = await db.Players.AsNoTracking()
            .Where(p => playerIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        return lines.Select(l => l with { Player = players.GetValueOrDefault(l.PlayerId) }).ToList();
    }

    /// <summary>
    /// The games of a season a season total is built from, oldest first. The gate this
    /// module exists for: official lines are written before a game is reconciled and go on
    /// being rewritten while it is played, so every game in progress has official lines and
    /// no derived ones — and reads as withheld without this. Same predicate
    /// <see cref="TeamGames"/> counts by, because what a season total is built from is what
    /// a season total can be short of.
    /// </summary>
    private static async Task<IReadOnlyList<Game>> CountedGamesAsync(
        WpblDbContext db, IReadOnlyList<int> seasonIds, CancellationToken cancellationToken)
    {
        if (seasonIds.Count == 0)
            return [];

        var games = await db.Games.AsNoTracking()
            .Include(g => g.HomeTeam)
            .Include(g => g.AwayTeam)
            .Where(g => seasonIds.Contains(g.SeasonId))
            .OrderBy(g => g.ScheduledStart)
            .ToListAsync(cancellationToken);

        return games.Where(Counts).ToList();
    }

    private static bool Counts(Game game) => game.CountsInStandings && GameStatus.IsFinal(game.Status);

    /// <summary>
    /// The subtraction itself, over a set of games already gated: an official line saying
    /// she did something, with nothing published of the same family beside it.
    /// </summary>
    private static async Task<IReadOnlyList<WithheldLine>> LinesAsync(
        WpblDbContext db,
        IReadOnlyList<Game> games,
        StatFamily family,
        int? playerId,
        CancellationToken cancellationToken)
    {
        if (games.Count == 0)
            return [];

        var gameIds = games.Select(g => g.Id).ToList();
        var byId = games.ToDictionary(g => g.Id);

        var official = family == StatFamily.Batting
            ? await OfficialBattingAsync(db, gameIds, playerId, cancellationToken)
            : await OfficialPitchingAsync(db, gameIds, playerId, cancellationToken);

        var published = family == StatFamily.Batting
            ? await PublishedAsync(
                db.PublishedBattingLines.AsNoTracking()
                    .Where(l => gameIds.Contains(l.GameId))
                    .Where(l => playerId == null || l.PlayerId == playerId)
                    .Select(l => new Published(l.GameId, l.PlayerId)),
                cancellationToken)
            : await PublishedAsync(
                db.PublishedPitchingLines.AsNoTracking()
                    .Where(l => gameIds.Contains(l.GameId))
                    .Where(l => playerId == null || l.PlayerId == playerId)
                    .Select(l => new Published(l.GameId, l.PlayerId)),
                cancellationToken);

        return official
            .Where(o => !published.Contains(new Published(o.GameId, o.PlayerId)))
            .Select(o => new WithheldLine
            {
                Game = byId[o.GameId],
                PlayerId = o.PlayerId,
                TeamId = o.TeamId,
                Family = family,
            })
            .OrderBy(l => l.Game.ScheduledStart)
            .ToList();
    }

    /// <summary>One official line's identity: who, where, and for which team.</summary>
    private readonly record struct Appearance(int GameId, int PlayerId, int TeamId);

    /// <summary>
    /// Only the games her official batting line says she did something in. A substitute
    /// who entered and never completed a plate appearance still gets an explicitly
    /// all-zero official line (api-recon caveat 26) and derives none, so without this the
    /// subtraction finds her in every game she sat through — and nothing was withheld
    /// from her there, because there was nothing to withhold. "Did something" is measured
    /// in the six counting stats the official line stores, which is all we hold.
    /// </summary>
    private static async Task<IReadOnlyList<Appearance>> OfficialBattingAsync(
        WpblDbContext db, IReadOnlyList<int> gameIds, int? playerId, CancellationToken cancellationToken) =>
        await db.BattingLines.AsNoTracking()
            .Where(l => gameIds.Contains(l.GameId))
            .Where(l => playerId == null || l.PlayerId == playerId)
            .Where(l => l.AtBats + l.Runs + l.Hits + l.RunsBattedIn + l.Walks + l.Strikeouts > 0)
            .Select(l => new Appearance(l.GameId, l.PlayerId, l.TeamId))
            .ToListAsync(cancellationToken);

    /// <summary>
    /// The pitching counterpart. Innings are the provider's thirds-notation string rather
    /// than a number, so the emptiness test happens here rather than in the query.
    /// </summary>
    private static async Task<IReadOnlyList<Appearance>> OfficialPitchingAsync(
        WpblDbContext db, IReadOnlyList<int> gameIds, int? playerId, CancellationToken cancellationToken)
    {
        var lines = await db.PitchingLines.AsNoTracking()
            .Where(l => gameIds.Contains(l.GameId))
            .Where(l => playerId == null || l.PlayerId == playerId)
            .ToListAsync(cancellationToken);

        return lines
            .Where(l => Innings.ToOuts(l.InningsPitched)
                + l.Hits + l.Runs + l.EarnedRuns + l.Walks + l.Strikeouts > 0)
            .Select(l => new Appearance(l.GameId, l.PlayerId, l.TeamId))
            .ToList();
    }

    /// <summary>One line the site does publish — the other side of the subtraction.</summary>
    private readonly record struct Published(int GameId, int PlayerId);

    private static async Task<HashSet<Published>> PublishedAsync(
        IQueryable<Published> lines, CancellationToken cancellationToken) =>
        (await lines.ToListAsync(cancellationToken)).ToHashSet();
}
