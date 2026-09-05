using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Curation;
using WpblStats.Core.Domain;
using WpblStats.Core.Presto;

namespace WpblStats.Data;

/// <summary>
/// Upserts a games-index snapshot into the season-scoped schema, keyed on provider ids.
/// Idempotent: re-ingesting the same payload changes nothing, and a snapshot older than
/// what a game already carries (per the provider's <c>updated_at</c>) never regresses it.
/// </summary>
public sealed class GamesIndexIngestor(WpblDbContext db)
{
    /// <param name="snapshotKey">
    /// The Archive key the payload was read from, stamped onto every game it updates so
    /// the row traces back to the captured response. Required rather than optional: a
    /// caller that can't say where the bytes came from shouldn't be writing rows.
    /// </param>
    public async Task IngestAsync(
        GamesIndexPayload payload, string snapshotKey, CancellationToken cancellationToken = default)
    {
        // Both saves below land together or not at all. They have to: between them the
        // entries this snapshot replaced are stored with nothing yet saying so, and the
        // schedule filters on exactly that column — so a reader served in the window gets
        // the same game twice, one of the two reading "Not Started" for ever, which is the
        // thing the filter exists to prevent (issue #110). A transaction is what closes it
        // rather than a reordering: the second save needs the keys the first one mints.
        //
        // It also changes what a failure leaves behind, deliberately: a snapshot that
        // throws partway now lands nothing at all, where it used to leave the upserts
        // stored with the mapping unresolved — the failure mode above, held until the next
        // snapshot rather than for a round trip. The job retries the whole snapshot every
        // poll either way, so what a persistently failing one costs is a schedule frozen
        // at its last good state, which is the state it is entitled to show.
        //
        // Explicit rather than through an execution strategy because none is configured;
        // adding EnableRetryOnFailure would need this wrapped in one to keep working.
        await using var visibleAtOnce = await db.Database.BeginTransactionAsync(cancellationToken);

        // The whole league fits in memory (32 games/season), so load everything and
        // upsert through the change tracker in one SaveChanges. Everything keys on
        // provider ids so unsaved rows (no database id yet) work like saved ones.
        var seasons = await db.Seasons.ToDictionaryAsync(s => s.ProviderId, cancellationToken);
        var teams = await db.Teams.Include(t => t.Season)
            .ToDictionaryAsync(t => (t.Season!.ProviderId, t.ProviderId), cancellationToken);
        var games = await db.Games.ToDictionaryAsync(g => g.ProviderId, cancellationToken);

        foreach (var entry in payload.Games)
        {
            var season = UpsertSeason(seasons, entry);
            var homeTeam = UpsertTeam(teams, season, entry.HomeTeamId, entry.HomeTeamName);
            var awayTeam = UpsertTeam(teams, season, entry.AwayTeamId, entry.AwayTeamName);
            UpsertGame(games, season, homeTeam, awayTeam, entry, snapshotKey);
        }

        await DataVersions.BumpIfChangedAsync(db, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        // Then, on the saved rows: the snapshot may have brought the entry that replaces one
        // already stored (api-recon caveat 2), and only this can say. It runs after the save
        // rather than beside the upserts because it groups entries by their season and their
        // two teams, and a row this snapshot created carries those as navigation properties
        // with no key behind them until it lands. The second bump is the mapping's own — a
        // snapshot that moved nothing leaves the cache warm, as one that moved no row does.
        await SupersededEntryResolver.StageAsync(db, games.Values, cancellationToken);
        await DataVersions.BumpIfChangedAsync(db, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        // Both bumps commit here too, so no version ever names the half-resolved state and
        // nothing can be cached against one — which matters more since #94, because a
        // version that no longer advances every poll no longer flushes such an entry a
        // minute later either.
        await visibleAtOnce.CommitAsync(cancellationToken);
    }

    private Season UpsertSeason(Dictionary<string, Season> seasons, GamesIndexGame entry)
    {
        if (!seasons.TryGetValue(entry.SeasonId, out var season))
        {
            season = new Season { ProviderId = entry.SeasonId };
            db.Seasons.Add(season);
            seasons.Add(entry.SeasonId, season);
        }

        if (entry.SeasonName.Length > 0)
            season.Name = entry.SeasonName;

        // The recorded judgement, and only where nothing better is stored: the league's own
        // game records are what actually settle this, and they are captured once a day where
        // this runs every poll, so the fallback's job is the hours before those records have
        // been read and never a correction to them (ADR-0012, issue #211). Written from here
        // rather than left to the league ingest so that a site whose league capture is
        // failing — an unreachable WordPress, a collection that changed shape — still knows
        // when the regular season ended, which is the one input the phase of every game
        // depends on and the one whose absence nothing downstream can notice.
        season.RegularSeasonEnd ??= RegularSeasonBoundary.Curated(season.ProviderId);
        return season;
    }

    private Team UpsertTeam(Dictionary<(string, string), Team> teams, Season season, string providerId, string name)
    {
        if (!teams.TryGetValue((season.ProviderId, providerId), out var team))
        {
            team = new Team { ProviderId = providerId, Season = season };
            db.Teams.Add(team);
            teams.Add((season.ProviderId, providerId), team);
        }

        if (TeamNames.ShouldReplace(team.Name, name))
            team.Name = name;
        return team;
    }

    private void UpsertGame(
        Dictionary<string, Game> games, Season season, Team homeTeam, Team awayTeam, GamesIndexGame entry, string snapshotKey)
    {
        if (!games.TryGetValue(entry.GameId, out var game))
        {
            game = new Game { ProviderId = entry.GameId };
            db.Games.Add(game);
            games.Add(entry.GameId, game);
        }
        else if (entry.UpdatedAt < game.SourceUpdatedAt)
        {
            // Snapshots can be ingested out of capture order (late-arriving files,
            // restarts); the provider's per-game clock decides which state is newest.
            return;
        }

        game.Season = season;
        game.HomeTeam = homeTeam;
        game.AwayTeam = awayTeam;
        game.Status = entry.Status;
        game.GameType = entry.GameType;
        game.CountsInStandings = entry.CountsInStandings;
        // Never lifted: the feed renders a start through the entry's own time zone, which
        // is the provider's Eastern default on the entries nobody filled in, so most
        // starts arrive an hour before first pitch (api-recon caveat 22). The league's own
        // record settles it where we hold one, and the curated correction covers the rest.
        // Recomputed on every snapshot rather than left alone, so a league record ingested
        // since the last poll reaches the column without waiting for anything.
        game.ScheduledStart = GameStart.Resolve(game.LeagueStart, entry.ScheduledStart, entry.TimeZone);
        // Read from the start above rather than from the feed's own value, and so written
        // after it: the classification's third signal is when the game is played, and the
        // feed's raw start is an hour early on most entries (caveat 22). Recomputed on
        // every snapshot for GameStart's reason as well as its own — the boundary this is
        // read against is written by the league-records ingest, which runs on a daily
        // cycle where this runs every poll, so the phase of every game catches up with a
        // boundary that moved within a snapshot of it moving (ADR-0012, issue #212).
        game.Phase = GamePhases.Classify(
            entry.IsPostSeason, entry.GameType, game.ScheduledStart, season.RegularSeasonEnd);
        game.CompletedAt = entry.CompletedAt;
        game.SourceUpdatedAt = entry.UpdatedAt ?? game.SourceUpdatedAt;
        game.HomeScore = entry.HomeScore;
        game.AwayScore = entry.AwayScore;

        // Venue context is taken from each snapshot as it comes, blanks included. The
        // tempting alternative — keeping a nonempty value a later snapshot blanked, as
        // TeamNames.ShouldReplace does for names — would leave the row holding one
        // snapshot's venue under another's provenance stamp, and the stamp is the
        // stronger promise (CONTEXT.md, "Provenance"). Nothing is lost either way: the
        // Archive holds every snapshot that ever carried the string. No venue field has
        // ever changed across the 5,653 archived snapshots regardless.
        game.Venue = entry.Venue;
        game.VenueAddress = entry.VenueAddress;
        game.VenueCity = entry.VenueCity;
        game.VenueState = entry.VenueState;
        game.VenueZip = entry.VenueZip;
        game.TimeZone = entry.TimeZone;
        game.IsWeatherDelay = entry.IsWeatherDelay;
        game.IsPostSeason = entry.IsPostSeason;
        game.IsSuspended = entry.IsSuspended;
        game.IsNoContest = entry.IsNoContest;
        game.Notes = entry.Notes;

        // Stamped after the staleness guard above, so the key always names the snapshot
        // whose values the row is actually holding.
        game.GamesIndexSnapshotKey = snapshotKey;
    }
}
