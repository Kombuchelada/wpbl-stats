using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WpblStats.Core.Archive;
using WpblStats.Core.Domain;
using WpblStats.Core.League;
using WpblStats.Core.Presto;
using WpblStats.Data;

namespace WpblStats.Ingest;

/// <summary>
/// Ingests archived REST snapshots into Postgres. Each poll lists the archive store's
/// <c>rest/games/</c> prefix, then <c>rest/boxscore/</c> (boxscores need the game row
/// the games index creates) and the tracking lists beside them, in key (= capture
/// timestamp) order so newer snapshots win, and keeps polling for objects capture adds
/// while running. Successfully
/// ingested objects are recorded in a database ledger (<see cref="IngestedSnapshot"/>),
/// so a restart resumes where it left off instead of replaying the whole archive.
/// </summary>
/// <remarks>
/// This runs inside the web host (<see cref="ArchiveIngest.AddArchiveIngest"/>), so no
/// failure here may end the process: whatever a cycle throws — a poisoned snapshot, an
/// unreachable bucket, a database blip — is logged and retried next poll while the site
/// keeps serving what Postgres already holds. The cost of that containment is that a
/// persistently failing ingest looks like a quiet news day; logs are the only signal
/// (ADR-0003).
/// </remarks>
public sealed class ArchiveIngestJob(
    IServiceProvider services,
    IConfiguration configuration,
    ILogger<ArchiveIngestJob> logger,
    IArchiveStore? archiveStore = null) : BackgroundService
{
    /// <summary>Ledger keys (= archive-store keys), cached for the poll loop.</summary>
    private readonly HashSet<string> _processed = [];

    private IArchiveStore _store = null!;

    /// <summary>
    /// Whether the first drain has finished. Until it has, quarantine changes are not
    /// reported: a rebuilt droplet replays the whole Archive, and every game that ever
    /// failed to reconcile would transition in — and often back out — as its snapshots go
    /// by, mailing about a season's worth of history that has long since resolved. The
    /// switch is instead synced once to the real state the moment the drain ends, which
    /// says the same thing in one ping and cannot miss a quarantine that arrived during it.
    /// </summary>
    private bool _caughtUp;

    /// <summary>Whether the startup sync below has actually landed; retried until it has.</summary>
    private bool _quarantineSynced;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _store = archiveStore ?? ArchiveStoreFactory.Create(configuration);
        var pollInterval = TimeSpan.FromSeconds(configuration.GetValue("Archive:PollSeconds", 60));

        var ledgerLoaded = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Loading the ledger is part of a cycle rather than a step before the
                // loop: a database that isn't up yet then costs one skipped poll instead
                // of leaving the host running with no ingest job in it.
                if (!ledgerLoaded)
                {
                    await LoadLedgerAsync(stoppingToken);
                    // Once per process start, and in the same cycle as the ledger read for
                    // the same reason: a database that isn't up yet costs one skipped poll.
                    // Replaying the ledger does not backfill a column (issue #72), so a
                    // deploy that adds one — or changes how a derived reading is computed —
                    // would otherwise wait for the next games-index snapshot to happen to
                    // arrive before the site reflected it.
                    await ResolveSupersededEntriesAsync(stoppingToken);
                    // The same trigger, one step further: a fix to how a boxscore is parsed
                    // or reconciled has to see the bytes again, and the ledger guarantees no
                    // poll will re-read them. Only quarantined games, and only their own
                    // snapshot — a whole-archive replay is what the version stamp is for.
                    await RederiveQuarantinedGamesAsync(stoppingToken);
                    ledgerLoaded = true;
                }

                var ingested = await IngestNewSnapshotsAsync(
                    "rest/games/", IngestGamesIndexSnapshotAsync, stoppingToken);
                ingested += await IngestNewSnapshotsAsync(
                    "rest/boxscore/", IngestBoxscoreSnapshotAsync, stoppingToken);
                // The complete TrackMan list, capture's companion to each boxscore
                // snapshot: same game rows, same accumulate-only tracking table, and the
                // boxscore embed's items field for field (#85). Ingest order between the
                // two does not decide which wins — that is the per-row capture stamp's —
                // so this sits next to the prefix it belongs with.
                ingested += await IngestNewSnapshotsAsync(
                    "rest/activity/", IngestTrackingActivitySnapshotAsync, stoppingToken);
                // After the games index for the same reason: the league's table names
                // seasons and teams, and the index is what creates them.
                ingested += await IngestNewSnapshotsAsync(
                    "rest/standings/", IngestStandingsSnapshotAsync, stoppingToken);
                // Last, and from a different provider: the league's own records only
                // decorate what the snapshots above created, so nothing waits on them.
                // Their order among themselves is the reference order — a game record
                // names its venue and its two teams, so those land first and the common
                // case never needs the healing that a late one would rely on.
                ingested += await IngestNewSnapshotsAsync(
                    "wp/players/", IngestPlayerDirectorySnapshotAsync, stoppingToken);
                ingested += await IngestNewSnapshotsAsync(
                    "wp/venues/", IngestLeagueVenueSnapshotAsync, stoppingToken);
                ingested += await IngestNewSnapshotsAsync(
                    "wp/teams/", IngestLeagueTeamSnapshotAsync, stoppingToken);
                ingested += await IngestNewSnapshotsAsync(
                    "wp/games/", IngestLeagueGameSnapshotAsync, stoppingToken);

                if (!_caughtUp)
                {
                    // Approximate by design: capture keeps appending while we catch up,
                    // so "caught up" means "drained everything the first scan saw".
                    _caughtUp = true;
                    logger.LogInformation("Caught up with the archive: {Count} snapshots ingested on startup", ingested);
                }

                // Its own flag rather than the one above, so a sync that fails on a blip
                // during container start is retried next poll. Sharing _caughtUp would
                // leave the switch green over a real quarantine for the life of the
                // process: the games it would have named never transition again.
                if (!_quarantineSynced)
                    _quarantineSynced = await SyncQuarantineSwitchAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // The job loop boundary: per-snapshot failures are already contained
                // below, so reaching here means the cycle itself failed — the store is
                // unreachable, or the ledger read did. Log and let the next poll retry;
                // the site keeps serving throughout. The guard is the stopping token
                // rather than the exception type because a bucket read that times out
                // arrives as a TaskCanceledException, and that must be retried like any
                // other failure; only a real shutdown may end the loop.
                logger.LogError(ex, "Ingest cycle failed; retrying in {PollInterval}", pollInterval);
            }

            await Task.Delay(pollInterval, stoppingToken);
        }
    }

    private async Task LoadLedgerAsync(CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WpblDbContext>();
        // Rows written by older ingest code are read as not ingested, so a deploy that
        // bumps IngestedSnapshot.CurrentVersion replays the objects behind them through
        // the new code instead of needing the SQL delete this issue was raised about
        // (#72). They stay in the table: re-ingesting one updates its row in place, and
        // the unique index on Path is what makes that the only option anyway.
        var stale = 0;
        foreach (var entry in await db.IngestedSnapshots.Select(s => new { s.Path, s.Version })
                     .ToListAsync(cancellationToken))
        {
            if (entry.Version >= IngestedSnapshot.CurrentVersion)
                _processed.Add(entry.Path);
            else
                stale++;
        }

        if (_processed.Count > 0)
            logger.LogInformation("Ledger holds {Count} already-ingested snapshots; skipping them", _processed.Count);
        if (stale > 0)
            logger.LogInformation(
                "Ledger holds {Count} snapshots ingested below version {Version}; re-ingesting them",
                stale, IngestedSnapshot.CurrentVersion);
    }

    /// <summary>
    /// Re-runs boxscore ingest over the snapshot each disagreeing game is holding, once per
    /// process start. A deployed derivation or parser fix changes what those bytes reduce
    /// to, and nothing else would notice: the snapshot is ledgered, so no poll re-reads it,
    /// and the game would go on disagreeing until the provider happened to publish another
    /// one (issue #72). Such games are a naturally tiny set, so this costs a handful of
    /// reads on a start that has nothing to fix.
    /// <para>
    /// Since ADR-0011 this is the only route by which a published line changes its source:
    /// a fix deployed here re-derives the game and the lines that now prove flip from the
    /// league's figures back to this site's. That is a deploy, which is the one moment
    /// ADR-0007 leaves a cache purge available — see <c>Settlement.IsSettled</c>, which no
    /// longer treats a disagreeing game as unsettled.
    /// </para>
    /// </summary>
    /// <remarks>
    /// Deliberately no quarantine switch: this runs before the drain, where the same
    /// reasoning that gates <see cref="_caughtUp"/> applies — the sync afterwards states the
    /// whole condition once, rather than mailing per game as they are re-derived.
    /// </remarks>
    private async Task RederiveQuarantinedGamesAsync(CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WpblDbContext>();
        var quarantined = await db.Games
            .Where(game => game.QuarantineReasons.Count > 0 && game.BoxscoreSnapshotKey != null)
            .Select(game => new { game.ProviderId, Key = game.BoxscoreSnapshotKey! })
            .ToListAsync(cancellationToken);

        var rederived = 0;
        foreach (var game in quarantined)
        {
            try
            {
                await IngestBoxscoreSnapshotAsync(game.Key, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Loud but non-fatal, like every other per-snapshot failure here: a game
                // whose snapshot has been swept out of the Archive, or a payload the new
                // code chokes on, must not cost the poll loop. Nothing is retried — the
                // game goes on disagreeing, which is where it already was.
                logger.LogError(ex, "Could not re-derive quarantined game {GameId} from {Key}", game.ProviderId, game.Key);
                continue;
            }

            rederived++;
        }

        if (quarantined.Count > 0)
            logger.LogInformation(
                "Re-derived {Count} of {Total} quarantined game(s) from their own snapshots on startup",
                rederived, quarantined.Count);
    }

    private async Task ResolveSupersededEntriesAsync(CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WpblDbContext>();
        var superseded = await SupersededEntryResolver.RunAsync(db, cancellationToken);

        logger.LogInformation(
            "Superseded schedule entries resolved on startup: {Count} entry(ies) the provider replaced",
            superseded);
    }

    private async Task<int> IngestNewSnapshotsAsync(
        string prefix,
        Func<string, CancellationToken, Task<string>> ingestSnapshot,
        CancellationToken cancellationToken)
    {
        // The store lists in key order, which the archive's timestamped filenames make
        // oldest-to-newest; .json filtering keeps stray objects (logs, notes) out.
        var pending = (await _store.ListAsync(prefix, cancellationToken))
            .Where(key => key.EndsWith(".json", StringComparison.Ordinal) && !_processed.Contains(key))
            .ToList();

        var ingested = 0;
        foreach (var key in pending)
        {
            try
            {
                var summary = await ingestSnapshot(key, cancellationToken);
                // The ledger write shares the guard: if it fails, the object simply isn't
                // marked and next poll re-ingests it (idempotent) rather than the
                // exception stalling the job loop. It must not observe the stopping
                // token, though — a shutdown arriving between the ingest commit and the
                // mark would otherwise split them, and the restarted job would replay
                // a snapshot it already ingested.
                await MarkIngestedAsync(key, CancellationToken.None);
                logger.LogInformation("Ingested {Key} ({Summary})", key, summary);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Loud but non-fatal: a bad snapshot must not block newer ones. Not marking
                // it ingested means it retries every poll — transient failures self-heal
                // (including a boxscore arriving before its games index), and a genuinely
                // malformed snapshot keeps failing loudly instead of aging out. Restarts
                // don't change this: only successes reach the ledger.
                logger.LogError(ex, "Failed to ingest {Key}; will retry next poll", key);
                continue;
            }

            ingested++;
        }

        return ingested;
    }

    private async Task MarkIngestedAsync(string key, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WpblDbContext>();
        // An upsert, because a re-ingest triggered by a version bump is writing over the
        // row that sent it back to the object: Path is unique, so adding a second one
        // would fail the whole mark and leave the snapshot replaying every start.
        var entry = await db.IngestedSnapshots.SingleOrDefaultAsync(s => s.Path == key, cancellationToken);
        if (entry is null)
        {
            entry = new IngestedSnapshot { Path = key };
            db.IngestedSnapshots.Add(entry);
        }

        entry.IngestedAt = DateTimeOffset.UtcNow;
        entry.Version = IngestedSnapshot.CurrentVersion;
        await db.SaveChangesAsync(cancellationToken);

        _processed.Add(key);
    }

    private async Task<string> IngestGamesIndexSnapshotAsync(string key, CancellationToken cancellationToken)
    {
        var payload = GamesIndexPayload.Parse(await _store.ReadAsync(key, cancellationToken));

        await using var scope = services.CreateAsyncScope();
        await new GamesIndexIngestor(scope.ServiceProvider.GetRequiredService<WpblDbContext>())
            .IngestAsync(payload, key, cancellationToken);

        return payload.SkippedGhostEntries == 0
            ? $"{payload.Games.Count} games"
            : $"{payload.Games.Count} games, {payload.SkippedGhostEntries} ghost entries skipped";
    }

    private async Task<string> IngestBoxscoreSnapshotAsync(string key, CancellationToken cancellationToken)
    {
        var payload = BoxscorePayload.Parse(await _store.ReadAsync(key, cancellationToken));

        await using var scope = services.CreateAsyncScope();
        await new BoxscoreIngestor(
                scope.ServiceProvider.GetRequiredService<WpblDbContext>(),
                scope.ServiceProvider.GetRequiredService<ILogger<BoxscoreIngestor>>(),
                _caughtUp ? scope.ServiceProvider.GetService<IQuarantineSwitch>() : null)
            .IngestAsync(payload, key, cancellationToken);

        return $"game {payload.GameId}";
    }

    private async Task<string> IngestTrackingActivitySnapshotAsync(string key, CancellationToken cancellationToken)
    {
        var payload = TrackingActivityPayload.Parse(await _store.ReadAsync(key, cancellationToken), key);

        await using var scope = services.CreateAsyncScope();
        await new BoxscoreIngestor(
                scope.ServiceProvider.GetRequiredService<WpblDbContext>(),
                scope.ServiceProvider.GetRequiredService<ILogger<BoxscoreIngestor>>())
            .IngestTrackingActivitiesAsync(payload, key, cancellationToken);

        // The count is worth logging where a boxscore's game id alone would do: most
        // objects under this prefix are the empty "no tracking for this game yet" body, so
        // the line that says otherwise is how a burst's arrival is seen in the log.
        return $"game {payload.GameId}, {payload.Activities.Count} activities";
    }

    /// <summary>
    /// States the current quarantine to the switch once the startup drain has finished,
    /// so a process that came up to a condition it never saw arrive still reports it.
    /// Free when nothing changed: healthchecks.io notifies on a change of status, so
    /// re-asserting a switch that is already red mails nobody.
    /// </summary>
    /// <returns>Whether it landed, and so whether the next cycle can stop trying.</returns>
    private async Task<bool> SyncQuarantineSwitchAsync(CancellationToken cancellationToken)
    {
        var quarantineSwitch = services.GetService<IQuarantineSwitch>();
        if (quarantineSwitch is null)
            return true;

        try
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<WpblDbContext>();
            return await quarantineSwitch.ReportAsync(
                await QuarantineState.CurrentAsync(db, cancellationToken), cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Contained here rather than at the loop boundary: this runs in the cycle that
            // finished the drain, and a failed sync must not read as a failed ingest of
            // everything that cycle actually landed.
            logger.LogWarning(ex, "Could not sync the quarantine switch after catching up — retrying next poll");
            return false;
        }
    }

    private async Task<string> IngestStandingsSnapshotAsync(string key, CancellationToken cancellationToken)
    {
        var payload = StandingsPayload.Parse(await _store.ReadAsync(key, cancellationToken));

        await using var scope = services.CreateAsyncScope();
        var teams = await new StandingsIngestor(scope.ServiceProvider.GetRequiredService<WpblDbContext>())
            .IngestAsync(payload, key, cancellationToken);

        // Zero means the snapshot reached less far into the season than the rows already
        // stored, so it was skipped rather than applied — worth saying, because a run of
        // them is the shape of snapshots arriving out of order.
        return teams == 0
            ? $"season {payload.SeasonId}, superseded"
            : $"{teams} teams, season {payload.SeasonId}";
    }

    private async Task<string> IngestPlayerDirectorySnapshotAsync(string key, CancellationToken cancellationToken)
    {
        var payload = PlayerDirectoryPayload.Parse(await _store.ReadAsync(key, cancellationToken));

        await using var scope = services.CreateAsyncScope();
        var (matched, unmatched) = await new PlayerDirectoryIngestor(
                scope.ServiceProvider.GetRequiredService<WpblDbContext>(),
                scope.ServiceProvider.GetRequiredService<ILogger<PlayerDirectoryIngestor>>())
            .IngestAsync(payload, cancellationToken);

        // The counts differ and all matter: records with no Presto id are mostly the
        // league's own unsigned players, records with one we don't know are players no
        // game has produced yet, and unreadable ones are a directory that changed shape
        // (docs/api-recon.md caveat 54) — a whole page of those updates nobody.
        return $"{matched} players updated, {unmatched} unmatched, " +
               $"{payload.WithoutStatsId} without a stats id, {payload.Unreadable} unreadable";
    }

    private async Task<string> IngestLeagueVenueSnapshotAsync(string key, CancellationToken cancellationToken)
    {
        var payload = LeagueVenuePayload.Parse(await _store.ReadAsync(key, cancellationToken));

        await using var scope = services.CreateAsyncScope();
        var count = await new LeagueVenueIngestor(scope.ServiceProvider.GetRequiredService<WpblDbContext>())
            .IngestAsync(payload, cancellationToken);

        return $"{count} venues";
    }

    private async Task<string> IngestLeagueTeamSnapshotAsync(string key, CancellationToken cancellationToken)
    {
        var payload = LeagueTeamPayload.Parse(await _store.ReadAsync(key, cancellationToken));

        await using var scope = services.CreateAsyncScope();
        var (matched, unmatched) = await new LeagueTeamIngestor(
                scope.ServiceProvider.GetRequiredService<WpblDbContext>(),
                scope.ServiceProvider.GetRequiredService<ILogger<LeagueTeamIngestor>>())
            .IngestAsync(payload, cancellationToken);

        return $"{matched} teams updated, {unmatched} unmatched";
    }

    private async Task<string> IngestLeagueGameSnapshotAsync(string key, CancellationToken cancellationToken)
    {
        var payload = LeagueGamePayload.Parse(await _store.ReadAsync(key, cancellationToken));

        await using var scope = services.CreateAsyncScope();
        var (matched, unmatched) = await new LeagueGameIngestor(
                scope.ServiceProvider.GetRequiredService<WpblDbContext>(),
                scope.ServiceProvider.GetRequiredService<ILogger<LeagueGameIngestor>>())
            .IngestAsync(payload, cancellationToken);

        // Unmatched is the number to watch: it is games the league has published and the
        // feed has not, which is normal a month out and a shape change if it grows.
        return $"{matched} games updated, {unmatched} unmatched";
    }
}
