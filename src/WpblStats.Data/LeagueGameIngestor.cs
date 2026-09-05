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
/// game for, and the count of unmatched records is the signal that the shape changed —
/// which is why it is kept rather than logged and forgotten (<see cref="LeagueGameJoin"/>).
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
        var seasonsSpokenFor = new HashSet<int>();
        foreach (var record in payload.Games)
        {
            var game = Match(record, byProviderId, games);
            if (game is null)
                continue;

            matched++;
            seasonsSpokenFor.Add(game.SeasonId);
            Apply(record, game, venues);
        }

        await StoreRegularSeasonEndAsync(payload, seasonsSpokenFor, cancellationToken);

        // Recomputed here as well as in the games index because this ingestor writes the
        // authority the resolution prefers: the league naming an entry by stats_game_id
        // settles a fork the feed's clock could only guess at, and it settles it on the
        // ingest that read it rather than on the next poll of the schedule.
        await SupersededEntryResolver.StageAsync(db, games, cancellationToken);

        var unmatched = payload.Games.Count - matched;

        // Written down as well as logged, because a log line is dropped the moment nobody
        // is reading it and this number only says anything next to the last one (ADR-0012,
        // issue #210). One row rewritten on every reading of the collection, which is
        // captured whole: what is true is true of this reading, and nothing accumulates.
        // Staged before the bump below on purpose — a changed count is news a reader's page
        // has to be re-rendered for, and a re-read that finds the same two numbers is not,
        // so it leaves the version and every cached page alone.
        var join = await db.LeagueGameJoins.SingleOrDefaultAsync(cancellationToken);
        if (join is null)
        {
            join = new LeagueGameJoin();
            db.LeagueGameJoins.Add(join);
        }

        join.Records = payload.Games.Count;
        join.Unmatched = unmatched;

        if (unmatched > 0)
            logger?.LogInformation(
                "League games: {Unmatched} record(s) matched no game the feed has produced; skipped",
                unmatched);

        await DataVersions.BumpIfChangedAsync(db, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return (matched, unmatched);
    }

    /// <summary>
    /// Writes the end of the regular season onto the seasons this collection speaks for
    /// (ADR-0012, issue #211). This ingestor is the one that can say: the league files each
    /// of its game records under a <c>game_type</c> term, and the latest date among those
    /// filed under <c>regular-season</c> is the boundary, which no part of the stats feed
    /// publishes and which the feed's own season end date actively misstates
    /// (<see cref="Season.RegularSeasonEnd"/>).
    /// </summary>
    /// <remarks>
    /// Two halves, deliberately asymmetric. The boundary is derived from every record in the
    /// collection, matched or not — a record's date is a fact the league published about its
    /// own schedule, and it does not stop being one because the stats feed has yet to mint a
    /// game for it. But which season that boundary belongs to can only come from the join:
    /// these records carry no season key of any kind, the same gap the team and player
    /// collections have, and the only thing in the payload that names a season is the games
    /// it matched. So a collection whose records join to nothing writes nothing, and the
    /// curated stand-in stays.
    /// <para>
    /// The consequence, stated rather than discovered later: a league collection spanning two
    /// seasons would write the later season's boundary onto both. That cannot happen while
    /// the league has played one season and publishes one schedule, and the fix when it can
    /// is a season key on the record rather than anything here — matching each record to its
    /// own game instead would make the boundary depend on the join succeeding for exactly the
    /// last game of the year, which is the failure this method is arranged to avoid.
    /// </para>
    /// </remarks>
    private async Task StoreRegularSeasonEndAsync(
        LeagueGamePayload payload, IReadOnlyCollection<int> seasonIds, CancellationToken cancellationToken)
    {
        if (seasonIds.Count == 0 || RegularSeasonBoundary.Derive(payload.Games) is not { } boundary)
            return;

        var seasons = await db.Seasons
            .Where(season => seasonIds.Contains(season.Id))
            .ToListAsync(cancellationToken);

        foreach (var season in seasons)
            season.RegularSeasonEnd = boundary;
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
                // A superseded entry is not a candidate for anything. Excluding it is what
                // removes the ambiguity that costs a real game its stadium and ticket line
                // for the hours between first pitch and going final (api-recon caveat 2):
                // the abandoned twin sits within the window on the same two teams, and the
                // guard below would otherwise read that as a shape change.
                !game.IsSuperseded &&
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
        // Recorded on the row because the superseded-entry resolution has to know at its own
        // time which entry the league pointed at, and everything else written below is
        // written on a date-and-teams match too, so none of it can say. Never cleared: this
        // ingestor is update-only by design, and a record that stops naming a row is
        // indistinguishable from a collection that has not been captured yet. If the league
        // ever named two entries for one fixture the resolution declines to hide either,
        // which is the right way round to be wrong.
        if (record.StatsGameId.Length > 0)
            game.IsLeagueConfirmed = true;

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
