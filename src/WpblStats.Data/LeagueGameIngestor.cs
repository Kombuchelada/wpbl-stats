using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WpblStats.Core.Curation;
using WpblStats.Core.Domain;
using WpblStats.Core.League;

namespace WpblStats.Data;

/// <summary>
/// Applies the league's own game records to the games the stats feed already produced —
/// the start the league states, the stadium it names, and where to buy a ticket or watch
/// (issue #76). Update-only and idempotent: a collection that goes away, changes shape or
/// drops a game leaves every stat in the database untouched.
/// </summary>
/// <remarks>
/// The join is two-tier, because the league's own key is only half published.
/// <c>stats_game_id</c> is empty on every record until a game goes final and filled on
/// every one that has, so the strong join exists exactly where the record is most worth
/// having; everything still to be played is matched on the record's start and its two
/// teams instead. That fallback is exact rather than approximate only because the team
/// records publish <c>stats_team_id</c> (<see cref="LeagueTeamIngestor"/>) — two given
/// teams meet at most once on a day, so a same-day pair of games tells itself apart.
/// <para>
/// An ambiguous match is no match. Nothing here is worth writing a start onto the wrong
/// game for, and the count of unmatched records is the signal that the shape changed.
/// </para>
/// </remarks>
public sealed class LeagueGameIngestor(WpblDbContext db, ILogger<LeagueGameIngestor>? logger = null)
{
    /// <summary>
    /// How far a league record's stated start may sit from a game's for the two to be the
    /// same game. Generous on purpose: the pair it has to tell apart is a 13:00 and an
    /// 18:30 on one date, and the thing it must tolerate is the feed's start being an hour
    /// out before the correction ever ran (api-recon caveat 22).
    /// </summary>
    private static readonly TimeSpan SameGameWindow = TimeSpan.FromHours(6);

    /// <returns>How many games the payload updated, and how many records matched none.</returns>
    public async Task<(int Matched, int Unmatched)> IngestAsync(
        LeagueGamePayload payload, CancellationToken cancellationToken = default)
    {
        var games = await db.Games
            .Include(g => g.HomeTeam)
            .Include(g => g.AwayTeam)
            .ToListAsync(cancellationToken);
        var byProviderId = games.ToDictionary(g => g.ProviderId);
        var venues = await db.Venues.ToDictionaryAsync(v => v.LeaguePostId, cancellationToken);

        var matched = 0;
        foreach (var record in payload.Games)
        {
            var game = Match(record, byProviderId, games);
            if (game is null)
                continue;

            matched++;
            Apply(record, game, venues);
        }

        var unmatched = payload.Games.Count - matched;
        if (unmatched > 0)
            logger?.LogInformation(
                "League games: {Unmatched} record(s) matched no game the feed has produced; skipped",
                unmatched);

        await DataVersions.BumpIfChangedAsync(db, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return (matched, unmatched);
    }

    /// <summary>The game this record is about, or null when nothing says so unambiguously.</summary>
    private static Game? Match(
        LeagueGameRecord record, IReadOnlyDictionary<string, Game> byProviderId, IReadOnlyList<Game> games)
    {
        if (record.StatsGameId.Length > 0)
            return byProviderId.GetValueOrDefault(record.StatsGameId);

        if (record.Start is not { } start ||
            record.HomeTeamPostId.Length == 0 ||
            record.AwayTeamPostId.Length == 0)
            return null;

        var candidates = games
            .Where(game =>
                game.HomeTeam?.LeaguePostId == record.HomeTeamPostId &&
                game.AwayTeam?.LeaguePostId == record.AwayTeamPostId &&
                game.ScheduledStart is { } scheduled &&
                (scheduled - start).Duration() < SameGameWindow)
            .Take(2)
            .ToList();

        // Exactly one, or none: a second candidate means the assumption this join rests on
        // — that two teams meet at most once on a day — has stopped holding, and writing to
        // either of them would be a guess.
        return candidates.Count == 1 ? candidates[0] : null;
    }

    private static void Apply(LeagueGameRecord record, Game game, IReadOnlyDictionary<string, Venue> venues)
    {
        game.LeagueStart = record.Start;

        // Carried into the rendered column here as well as in the games index, so a league
        // record reaches the site on the ingest that read it rather than on the next poll
        // of the schedule. GameStart owns why this is the one-sided form.
        game.ScheduledStart = GameStart.Prefer(game.LeagueStart, game.ScheduledStart);

        // A venue we have no record of leaves the pointer alone rather than clearing it:
        // the collections are captured and ingested independently, so "not ingested yet"
        // and "no longer published" look identical from here, and only one of them is a
        // reason to stop naming the stadium a game was played at.
        if (venues.TryGetValue(record.VenuePostId, out var venue))
            game.LeagueVenue = venue;

        game.TicketStatus = record.TicketStatus;
        game.TicketUrl = record.TicketUrl;
        game.WatchEspnPlusUrl = record.WatchEspnPlusUrl;
        game.WatchYouTubeUrl = record.WatchYouTubeUrl;
        game.LeagueProfileUrl = record.ProfileUrl;
    }
}
