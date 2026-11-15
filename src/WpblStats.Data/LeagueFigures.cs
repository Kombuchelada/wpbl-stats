using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Derived;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

/// <summary>
/// One published stat line whose figures are the league's own rather than this site's:
/// whose it is, which game it belongs to, and which of her two lines it was.
/// <see cref="Player"/> is loaded only by the caller that names her.
/// </summary>
public sealed record LeagueFigure
{
    public required Game Game { get; init; }
    public required int PlayerId { get; init; }
    public required int TeamId { get; init; }
    public required StatFamily Family { get; init; }

    /// <summary>Null unless the caller asked for names — see <see cref="LeagueFigures.EverywhereAsync"/>.</summary>
    public Player? Player { get; init; }

    /// <summary>The distinct games a set of these came from, oldest first.</summary>
    public static IReadOnlyList<Game> Games(IEnumerable<LeagueFigure> figures) =>
        figures.Select(f => f.Game).DistinctBy(g => g.Id).OrderBy(g => g.ScheduledStart).ToList();
}

/// <summary>
/// Which games a page's figures came out of the league's box score for (ADR-0011). The atom
/// is one player's batting or pitching in one game, and the test is a column rather than a
/// subtraction: <see cref="PublishedBattingLine.Source"/> already records which record won,
/// resolved once at ingest, so every surface asks the same stored answer instead of
/// recomputing a fallback it could get subtly wrong.
///
/// <para>
/// This exists as a module for the reason the retired <c>WithheldLines</c> did, and answers
/// a different question. That one asked what a page was <em>missing</em>, and every surface
/// built on it
/// needed a per-player slice, because the disclosure was attached to the row whose total was
/// short. Nothing is missing now, so nothing is sliced: ADR-0011's third decision puts the
/// disclosure on the page rather than the figure, and what a page needs is one list of games
/// and no index over it. The scoping methods below are the whole interface, one per shape of
/// page, because <em>which</em> games count depends on what the page is showing and getting
/// that wrong is how a page ends up disclosing somebody else's fallback.
/// </para>
///
/// <para>
/// Fielding is deliberately not here. Those figures are the league's too — fielding is taken
/// and not rebuilt, and has been since <c>8221b59</c> — but that is a standing property of
/// the family rather than something that varies game by game, so it is stated once on
/// <c>/about</c> rather than counted into a per-page notice that would then fire on every
/// page with a fielding table and say nothing a reader could act on.
/// </para>
/// </summary>
public static class LeagueFigures
{
    /// <summary>
    /// The games behind a season total whose lines include the league's own — what the
    /// leaderboards and the home page's leaders strip disclose.
    ///
    /// <paramref name="family"/> scopes it to the one a page is showing, and is not
    /// optional decoration: a batting board whose every figure this site proved must not
    /// carry a notice because some pitcher's line elsewhere fell back.
    ///
    /// <para>
    /// <paramref name="phase"/> is required for the same reason and one step further: the
    /// totals a board ranks are one phase's since ADR-0012, so a notice that counted the
    /// other one would name games no row on the page comes from. Required rather than
    /// defaulted, because a default is exactly the unanswered question issue #213 exists
    /// to make impossible.
    /// </para>
    /// </summary>
    public static async Task<IReadOnlyList<Game>> BehindSeasonsAsync(
        WpblDbContext db,
        IEnumerable<int> seasonIds,
        GamePhase phase,
        StatFamily? family = null,
        CancellationToken cancellationToken = default)
    {
        var ids = seasonIds.Distinct().ToList();
        if (ids.Count == 0)
            return [];

        return LeagueFigure.Games(await FiguresAsync(
            db, family, ids, playerIds: null, teamIds: null, [phase], cancellationToken));
    }

    /// <summary>
    /// The games behind one player's season lines and game logs. Scoped to the sections her
    /// page renders, not to her career: everything on that page is one year's, so a notice
    /// counting an earlier one would name games no row there comes from.
    /// <para>
    /// <paramref name="playerIds"/> is every id the feed minted her — a trade, a
    /// postseason (#227) — because her page shows the games of all of them, and a notice
    /// asking about one would stay silent about a fallback in a game listed right under it.
    /// </para>
    /// </summary>
    /// <remarks>
    /// A list of sections rather than one season and phase, because the player page has
    /// rendered more than one since #215 — her season and her postseason are two sections
    /// of one page — and the notice is the page's rather than any table's (ADR-0011), so it
    /// counts the games behind every figure on it. A section names its season as well as its
    /// phase because the provider files a postseason under a season of its own
    /// (docs/api-recon.md caveat 55), so the two sections of one year are two seasons. Still a list a caller names rather than a
    /// phase left unsaid: what a page discloses is what a page shows, and the way to get
    /// that wrong is to stop stating it.
    /// </remarks>
    public static Task<IReadOnlyList<Game>> BehindPlayerAsync(
        WpblDbContext db,
        IReadOnlyList<int> playerIds,
        IReadOnlyList<(int SeasonId, GamePhase Phase)> sections,
        CancellationToken cancellationToken = default)
        => BehindSectionsAsync(db, playerIds, teamIds: null, sections, cancellationToken);

    /// <summary>
    /// The games behind one club's totals. Scoped by the team on the published line rather
    /// than by the game's two clubs: a fallback in the other dugout is not this team's
    /// column to answer for. Over every team row of the club the page draws on — the feed
    /// gives a club a second id for the postseason, under a season of its own
    /// (docs/api-recon.md caveat 55) — and, as for a player, over the season and phase
    /// pairs the page renders a section for.
    /// </summary>
    public static Task<IReadOnlyList<Game>> BehindTeamAsync(
        WpblDbContext db,
        IReadOnlyList<int> teamIds,
        IReadOnlyList<(int SeasonId, GamePhase Phase)> sections,
        CancellationToken cancellationToken = default)
        => BehindSectionsAsync(db, playerIds: null, teamIds, sections, cancellationToken);

    /// <summary>
    /// The games behind a page of sections, for whichever subject the ids name: the player
    /// page's and the team page's notice are one question asked of different lines.
    /// </summary>
    private static async Task<IReadOnlyList<Game>> BehindSectionsAsync(
        WpblDbContext db,
        IReadOnlyList<int>? playerIds,
        IReadOnlyList<int>? teamIds,
        IReadOnlyList<(int SeasonId, GamePhase Phase)> sections,
        CancellationToken cancellationToken)
    {
        if (sections.Count == 0)
            return [];

        var figures = await FiguresAsync(
            db, family: null,
            seasonIds: sections.Select(s => s.SeasonId).Distinct().ToList(),
            playerIds, teamIds,
            phases: sections.Select(s => s.Phase).Distinct().ToList(),
            cancellationToken);

        // The query is over every season and every phase named, which is wider than the
        // pairs whenever there are two sections; the pairs are what the page shows.
        return LeagueFigure.Games(figures.Where(f => sections.Contains((f.Game.SeasonId, f.Game.Phase))));
    }

    /// <summary>
    /// How many games across the site have a figure of the league's behind them — the
    /// footer's standing count, which renders on every page of the site and wants a number
    /// rather than a set. Two column projections and a distinct, no entities loaded: the
    /// footer used to be one cheap query and must not become the reason a page render
    /// slows down.
    /// <para>
    /// Phase-blind, like <see cref="EverywhereAsync"/> and for its reason: this is a count
    /// of games and not a total, it renders under a postseason box score as readily as
    /// under a leaderboard, and the page it links to lists every one of them. The scoping
    /// methods above are where a phase is named, because those answer for a figure on the
    /// page rather than for the site.
    /// </para>
    /// </summary>
    public static async Task<int> CountAsync(
        WpblDbContext db, CancellationToken cancellationToken = default)
    {
        var batting = await db.PublishedBattingLines.AsNoTracking()
            .Where(l => l.Source == LineSource.League && l.Game!.CountsInStandings)
            .Select(l => new { l.GameId, l.Game!.Status })
            .Distinct()
            .ToListAsync(cancellationToken);

        var pitching = await db.PublishedPitchingLines.AsNoTracking()
            .Where(l => l.Source == LineSource.League && l.Game!.CountsInStandings)
            .Select(l => new { l.GameId, l.Game!.Status })
            .Distinct()
            .ToListAsync(cancellationToken);

        // The rest of CountsTowardSeasonTotals, in memory for the reason the aggregator
        // does it there: a final status is a prefix of a provider string, not an equality.
        return batting.Concat(pitching)
            .Where(g => GameStatus.IsFinal(g.Status))
            .Select(g => g.GameId)
            .Distinct()
            .Count();
    }

    /// <summary>
    /// Every one of them across the site, with the players loaded — the list
    /// <c>/quarantine</c> is, now that it is a list of whose figures are the league's
    /// rather than a list of what is missing.
    /// </summary>
    public static async Task<IReadOnlyList<LeagueFigure>> EverywhereAsync(
        WpblDbContext db, CancellationToken cancellationToken = default)
    {
        // Every phase, and the one caller that says so. This is a list of games whose
        // figures are the league's rather than a total of anything, and a postseason game
        // whose line fell back is exactly as much the league's as an August one — leaving
        // it out would make /quarantine quietly stop describing part of the site
        // (ADR-0012, issue #213).
        var figures = await FiguresAsync(
            db, family: null, seasonIds: null, playerIds: null, teamIds: null, phases: null,
            cancellationToken: cancellationToken, withTeams: true);

        var playerIds = figures.Select(f => f.PlayerId).Distinct().ToList();
        var players = await db.Players.AsNoTracking()
            .Where(p => playerIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        return figures.Select(f => f with { Player = players.GetValueOrDefault(f.PlayerId) }).ToList();
    }

    /// <summary>
    /// The one query, in both families. The finality gate is fielding's and the
    /// aggregator's: <see cref="Game.CountsInStandings"/> is what the database can be asked
    /// and <see cref="Game.CountsTowardSeasonTotals"/> is the rest of it in memory, because
    /// a game's status comes from the games index while its lines come from a box score and
    /// two ingest runs can disagree until the second catches up. A game put back in progress
    /// keeps its published lines and stops being something a page discloses, which is the
    /// same answer the season totals give.
    ///
    /// <para>
    /// <paramref name="withTeams"/> is off by default because only <c>/quarantine</c>
    /// renders a fixture heading from these games; every other caller wants a provider id
    /// for a deep link and a date to sort by, and the notice queries run on every player,
    /// team and leaderboard render.
    /// </para>
    /// </summary>
    private static async Task<IReadOnlyList<LeagueFigure>> FiguresAsync(
        WpblDbContext db,
        StatFamily? family,
        IReadOnlyList<int>? seasonIds,
        IReadOnlyList<int>? playerIds,
        IReadOnlyList<int>? teamIds,
        IReadOnlyList<GamePhase>? phases,
        CancellationToken cancellationToken,
        bool withTeams = false)
    {
        var figures = new List<LeagueFigure>();

        if (family != StatFamily.Pitching)
        {
            var batting = db.PublishedBattingLines.AsNoTracking()
                .Include(l => l.Game!)
                .Where(l => l.Source == LineSource.League)
                .Where(l => l.Game!.CountsInStandings);

            if (withTeams)
                batting = batting
                    .Include(l => l.Game!).ThenInclude(g => g.HomeTeam)
                    .Include(l => l.Game!).ThenInclude(g => g.AwayTeam);

            if (phases is not null)
                batting = batting.Where(l => phases.Contains(l.Game!.Phase));
            if (seasonIds is not null)
                batting = batting.Where(l => seasonIds.Contains(l.Game!.SeasonId));
            if (playerIds is not null)
                batting = batting.Where(l => playerIds.Contains(l.PlayerId));
            if (teamIds is not null)
                batting = batting.Where(l => teamIds.Contains(l.TeamId));

            figures.AddRange((await batting.ToListAsync(cancellationToken))
                .Where(l => l.Game!.CountsTowardSeasonTotals)
                .Select(l => new LeagueFigure
                {
                    Game = l.Game!,
                    PlayerId = l.PlayerId,
                    TeamId = l.TeamId,
                    Family = StatFamily.Batting,
                }));
        }

        if (family != StatFamily.Batting)
        {
            var pitching = db.PublishedPitchingLines.AsNoTracking()
                .Include(l => l.Game!)
                .Where(l => l.Source == LineSource.League)
                .Where(l => l.Game!.CountsInStandings);

            if (withTeams)
                pitching = pitching
                    .Include(l => l.Game!).ThenInclude(g => g.HomeTeam)
                    .Include(l => l.Game!).ThenInclude(g => g.AwayTeam);

            if (phases is not null)
                pitching = pitching.Where(l => phases.Contains(l.Game!.Phase));
            if (seasonIds is not null)
                pitching = pitching.Where(l => seasonIds.Contains(l.Game!.SeasonId));
            if (playerIds is not null)
                pitching = pitching.Where(l => playerIds.Contains(l.PlayerId));
            if (teamIds is not null)
                pitching = pitching.Where(l => teamIds.Contains(l.TeamId));

            figures.AddRange((await pitching.ToListAsync(cancellationToken))
                .Where(l => l.Game!.CountsTowardSeasonTotals)
                .Select(l => new LeagueFigure
                {
                    Game = l.Game!,
                    PlayerId = l.PlayerId,
                    TeamId = l.TeamId,
                    Family = StatFamily.Pitching,
                }));
        }

        return figures.OrderBy(f => f.Game.ScheduledStart).ToList();
    }
}
