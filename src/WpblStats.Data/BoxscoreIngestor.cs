using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WpblStats.Core.Archive;
using WpblStats.Core.Curation;
using WpblStats.Core.Derived;
using WpblStats.Core.Domain;
using WpblStats.Core.Presto;

namespace WpblStats.Data;

/// <summary>
/// Upserts a boxscore snapshot — players, per-player game lines, linescores, and
/// play-by-play — keyed on provider ids. Idempotent: re-ingesting the same payload changes nothing, and a snapshot
/// older than what the game already carries (per the provider's <c>source_updated_at</c>)
/// never regresses it. The newest snapshot wins wholesale: lines it no longer contains are
/// deleted, so post-hoc corrections replace stale rows instead of leaving them behind.
/// </summary>
/// <param name="quarantineSwitch">
/// Told when a game starts or stops disagreeing for a reason that may be this site's
/// (<see cref="QuarantineCauses.MayBeThisSites"/>). Optional, and absent by default: a
/// caller with nobody watching it — a test, a local run, the startup catch-up that would
/// otherwise re-announce a whole replayed archive — passes nothing and pings nothing.
/// </param>
public sealed class BoxscoreIngestor(
    WpblDbContext db, ILogger<BoxscoreIngestor>? logger = null, IQuarantineSwitch? quarantineSwitch = null)
{
    /// <summary>
    /// Set when this snapshot moved the game into or out of the set the switch reports, so
    /// the switch is told about a change rather than about every hourly re-ingest of a
    /// final game. Measured on the reported set and not on "does it disagree at all": a
    /// game that acquires a defect of the league's has changed nothing the switch would
    /// say, and reporting it would re-ping the same state.
    /// </summary>
    private bool _quarantineChanged;

    /// <param name="snapshotKey">
    /// The Archive key the payload was read from. Because the newest snapshot wins
    /// wholesale, stamping it on the game makes it the provenance of every row this
    /// ingest writes — lines, plays, and the derived lines the aggregates are built from.
    /// Required rather than optional: a caller that can't say where the bytes came from
    /// shouldn't be writing rows.
    /// </param>
    public async Task IngestAsync(
        BoxscorePayload payload, string snapshotKey, CancellationToken cancellationToken = default)
    {
        if (payload.IsEmptyShell)
            return; // Pre-game shell: nothing to ingest, and nothing worth stamping.

        // The games index is ingested first (the archive worker scans it first); a boxscore
        // for an unknown game means that hasn't happened yet, so fail loudly and let the
        // caller retry after the index lands.
        var game = await db.Games
                .Include(g => g.HomeTeam)
                .Include(g => g.AwayTeam)
                .SingleOrDefaultAsync(g => g.ProviderId == payload.GameId, cancellationToken)
            ?? throw new InvalidOperationException(
                $"Game '{payload.GameId}' has not been ingested from the games index yet.");

        // Out-of-order snapshot; the provider's per-game clock decides which *stats* are
        // newest, and an unstamped snapshot never overrides a stamped one. Tracking
        // activities are exempt from the guard: reconciliation does not advance
        // source_updated_at (caveat 20), so this clock cannot rank them, and an older
        // snapshot can hold activities the provider's 200-item cap has since rolled off.
        if (game.BoxscoreUpdatedAt is not null &&
            !(payload.SourceUpdatedAt >= game.BoxscoreUpdatedAt))
        {
            if (payload.TrackingActivities.Count == 0)
                return; // The hot path — thousands of snapshots per game carry no tracking.

            await UpsertTrackingActivitiesAsync(
                game, payload.TrackingActivities, snapshotKey, cancellationToken);
            await DataVersions.BumpIfChangedAsync(db, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        var players = await db.Players.ToDictionaryAsync(p => p.ProviderId, cancellationToken);
        var linescores = await db.Linescores.Where(l => l.GameId == game.Id)
            .ToDictionaryAsync(l => l.TeamId, cancellationToken);
        var battingLines = await db.BattingLines.Include(l => l.Player).Where(l => l.GameId == game.Id)
            .ToDictionaryAsync(l => l.Player!.ProviderId, cancellationToken);
        var pitchingLines = await db.PitchingLines.Include(l => l.Player).Where(l => l.GameId == game.Id)
            .ToDictionaryAsync(l => l.Player!.ProviderId, cancellationToken);
        var fieldingLines = await db.FieldingLines.Include(l => l.Player).Where(l => l.GameId == game.Id)
            .ToDictionaryAsync(l => l.Player!.ProviderId, cancellationToken);

        UpsertTeam(game, ResolveTeam(game, payload.AwayTeam.TeamId, "Boxscore team"), payload.AwayTeam, players, linescores, battingLines, pitchingLines, fieldingLines);
        UpsertTeam(game, ResolveTeam(game, payload.HomeTeam.TeamId, "Boxscore team"), payload.HomeTeam, players, linescores, battingLines, pitchingLines, fieldingLines);
        await UpsertPlaysAsync(game, payload, cancellationToken);
        await UpsertTrackingActivitiesAsync(
            game, payload.TrackingActivities, snapshotKey, cancellationToken);
        await DeriveAndReconcileAsync(game, payload, players, snapshotKey, cancellationToken);

        // Lines the newest snapshot no longer contains are stale corrections.
        db.BattingLines.RemoveRange(battingLines.Values);
        db.PitchingLines.RemoveRange(pitchingLines.Values);
        db.FieldingLines.RemoveRange(fieldingLines.Values);

        game.BoxscoreUpdatedAt = payload.SourceUpdatedAt ?? game.BoxscoreUpdatedAt;

        // Past both early returns above, so the key always names the snapshot whose rows
        // the game is actually holding — never a superseded one that changed nothing.
        game.BoxscoreSnapshotKey = snapshotKey;
        await DataVersions.BumpIfChangedAsync(db, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        // Aggregates always reflect the stored derived lines — including a quarantine
        // or a regression that just removed some.
        await new SeasonAggregator(db).RecomputeAsync(cancellationToken);

        await ReportQuarantineChangeAsync(cancellationToken);
    }

    /// <summary>
    /// Tells the switch what is quarantined now, after the change is committed — never
    /// before, because an alert naming a game a rolled-back transaction never quarantined
    /// is worse than no alert. Read from the database rather than assembled here for the
    /// same reason: what the site shows is what the alert should name.
    /// </summary>
    private async Task ReportQuarantineChangeAsync(CancellationToken cancellationToken)
    {
        if (!_quarantineChanged || quarantineSwitch is null)
            return;

        try
        {
            await quarantineSwitch.ReportAsync(await QuarantineState.CurrentAsync(db, cancellationToken), cancellationToken);
        }
        catch (Exception ex)
        {
            // The switch swallows its own ping failures; this catches everything around
            // one. A notification must never cost a snapshot: the rows are already
            // committed, and throwing here would replay an ingest that succeeded.
            //
            // Cancellation is caught too, unlike everywhere else in this class. The caller
            // marks the snapshot ingested *after* this returns, so a shutdown landing in
            // the middle of a ping would otherwise commit the rows and skip the ledger
            // mark — and this call widened that window from EF work to an HTTP timeout.
            // A ping lost to a restart is the cheaper half of that trade by a wide margin.
            logger?.LogWarning(ex, "Could not report a quarantine change to the switch");
        }
    }

    /// <summary>
    /// Derives the complete stat lines from play-by-play once a game is final, and
    /// stores only the ones that reconcile against the official boxscore totals. The
    /// discrepancies are recorded on the game whatever their scope; which lines they cost
    /// is <see cref="ReconciliationReport.Publishable"/>'s to decide (#80). A disagreement
    /// that names a player withholds her batting or her pitching for this game and lets
    /// the rest of it publish; one that names the game quarantines it whole.
    /// <para>
    /// What a line the derivation could not prove publishes instead is
    /// <see cref="UpsertPublishedLinesAsync"/>'s, and it is the same pass on purpose: the
    /// two records are both in hand exactly here, and resolving the choice anywhere later
    /// is the per-read-site coalescing ADR-0011 rejected.
    /// </para>
    /// </summary>
    private async Task DeriveAndReconcileAsync(
        Game game, BoxscorePayload payload, Dictionary<string, Player> players, string snapshotKey,
        CancellationToken cancellationToken)
    {
        // Read before the assignments below overwrite it: what is worth logging — and
        // worth telling the switch about — is the *transition*, not the state. A final
        // game is re-ingested on every snapshot the reconciliation watch takes — hourly,
        // for as many days as Capture__ReconciliationDays — so reporting the state would
        // repeat one quarantine a few hundred times and bury the night it happened.
        //
        // Two transitions, deliberately not one. The log records any game that starts or
        // stops disagreeing, whoever the classifier blames, because the log is the record
        // of what the ingest found. The switch hears only about the half that may be this
        // site's (#171), because that is what somebody has to act on.
        var wasQuarantined = game.IsQuarantined;
        var wasOurs = QuarantineCauses.MayBeThisSites(game.ProviderId, game.QuarantineReasons);

        DerivedGame? derived = null;
        PublishedGame? published = null;
        if (GameStatus.IsFinal(payload.GameStatus))
        {
            var report = Reconciliation.Reconcile(payload);
            game.QuarantineReasons = report.Discrepancies.Select(d => d.Description).ToList();
            game.Reattributions = report.Reattributions.ToList();
            derived = report.Publishable;

            // What each line publishes from, resolved once here rather than at each read
            // site (ADR-0011). Only a final game has published lines, for the same reason
            // it only has derived ones: an official line moves with every play, so one
            // taken mid-game is a figure that is about to change.
            published = PublishedLines.Choose(payload, derived);

            if (!report.IsClean && !wasQuarantined)
                logger?.LogError(
                    "Game {GameId} QUARANTINED — derived totals disagree with the official boxscore: {Discrepancies}",
                    game.ProviderId, string.Join("; ", report.Discrepancies));
            else if (report.IsClean && wasQuarantined)
                // The recovery the nightly sweep exists to stop waiting for, and the
                // only record that it happened: nothing else marks a game going quiet.
                logger?.LogInformation(
                    "Game {GameId} reconciles again — quarantine lifted by snapshot {SnapshotKey}",
                    game.ProviderId, snapshotKey);
        }
        else
        {
            // A final game the provider has un-finalised: rare, but it lifts a quarantine
            // as surely as a corrected snapshot does, and the switch has to hear about it.
            game.QuarantineReasons = [];
            game.Reattributions = [];
        }

        _quarantineChanged =
            QuarantineCauses.MayBeThisSites(game.ProviderId, game.QuarantineReasons) != wasOurs;

        var battingLines = await db.DerivedBattingLines.Include(l => l.Player).Where(l => l.GameId == game.Id)
            .ToDictionaryAsync(l => l.Player!.ProviderId, cancellationToken);
        var pitchingLines = await db.DerivedPitchingLines.Include(l => l.Player).Where(l => l.GameId == game.Id)
            .ToDictionaryAsync(l => l.Player!.ProviderId, cancellationToken);

        foreach (var stats in derived?.Batting ?? [])
        {
            if (!battingLines.Remove(stats.PlayerProviderId, out var line))
            {
                line = new DerivedBattingLine { Game = game, Player = players[stats.PlayerProviderId] };
                db.DerivedBattingLines.Add(line);
            }

            line.Team = ResolveTeam(game, stats.TeamProviderId, "Derived batting team");
            line.PlateAppearances = stats.PlateAppearances;
            line.AtBats = stats.AtBats;
            line.Runs = stats.Runs;
            line.Hits = stats.Hits;
            line.Doubles = stats.Doubles;
            line.Triples = stats.Triples;
            line.HomeRuns = stats.HomeRuns;
            line.RunsBattedIn = stats.RunsBattedIn;
            line.Walks = stats.Walks;
            line.HitByPitch = stats.HitByPitch;
            line.Strikeouts = stats.Strikeouts;
            line.StolenBases = stats.StolenBases;
            line.CaughtStealing = stats.CaughtStealing;
            line.SacrificeFlies = stats.SacrificeFlies;
            line.SacrificeHits = stats.SacrificeHits;
            line.HitIntoDoublePlays = stats.HitIntoDoublePlays;
        }

        foreach (var stats in derived?.Pitching ?? [])
        {
            if (!pitchingLines.Remove(stats.PlayerProviderId, out var line))
            {
                line = new DerivedPitchingLine { Game = game, Player = players[stats.PlayerProviderId] };
                db.DerivedPitchingLines.Add(line);
            }

            line.Team = ResolveTeam(game, stats.TeamProviderId, "Derived pitching team");
            line.Outs = stats.Outs;
            line.BattersFaced = stats.BattersFaced;
            line.Hits = stats.Hits;
            line.Runs = stats.Runs;
            line.EarnedRuns = stats.EarnedRuns;
            line.Walks = stats.Walks;
            line.HitByPitch = stats.HitByPitch;
            line.Strikeouts = stats.Strikeouts;
            line.HomeRuns = stats.HomeRuns;
        }

        // Leftovers are stale: the game regressed to non-final, got quarantined, or a
        // correction removed a player's line.
        db.DerivedBattingLines.RemoveRange(battingLines.Values);
        db.DerivedPitchingLines.RemoveRange(pitchingLines.Values);

        await UpsertPublishedLinesAsync(game, published, players, cancellationToken);
    }

    /// <summary>
    /// Writes the line each player actually publishes, from whichever record won
    /// (ADR-0011, issue #166). Neither source table is touched: this is a third row beside
    /// them saying which of the two the site is standing behind. Three fields are this
    /// table's own rather than a copy — <see cref="PublishedBattingLine.Source"/>, the team,
    /// which comes from the box score's roster entry whichever record won, and a fallback
    /// line's <see cref="PublishedBattingLine.PlateAppearances"/>, which is reconstructed
    /// because the official record does not carry it.
    /// </summary>
    /// <param name="published">
    /// Null when the game is not final, which empties both tables for it — the same
    /// treatment the derived lines get, and for the same reason.
    /// </param>
    private async Task UpsertPublishedLinesAsync(
        Game game, PublishedGame? published, Dictionary<string, Player> players,
        CancellationToken cancellationToken)
    {
        var battingLines = await db.PublishedBattingLines.Include(l => l.Player).Where(l => l.GameId == game.Id)
            .ToDictionaryAsync(l => l.Player!.ProviderId, cancellationToken);
        var pitchingLines = await db.PublishedPitchingLines.Include(l => l.Player).Where(l => l.GameId == game.Id)
            .ToDictionaryAsync(l => l.Player!.ProviderId, cancellationToken);

        foreach (var stats in published?.Batting ?? [])
        {
            if (!battingLines.Remove(stats.PlayerProviderId, out var line))
            {
                line = new PublishedBattingLine { Game = game, Player = players[stats.PlayerProviderId] };
                db.PublishedBattingLines.Add(line);
            }

            line.Team = ResolveTeam(game, stats.TeamProviderId, "Published batting team");
            line.Source = stats.Source;
            line.PlateAppearances = stats.PlateAppearances;
            line.AtBats = stats.AtBats;
            line.Runs = stats.Runs;
            line.Hits = stats.Hits;
            line.Doubles = stats.Doubles;
            line.Triples = stats.Triples;
            line.HomeRuns = stats.HomeRuns;
            line.RunsBattedIn = stats.RunsBattedIn;
            line.Walks = stats.Walks;
            line.HitByPitch = stats.HitByPitch;
            line.Strikeouts = stats.Strikeouts;
            line.StolenBases = stats.StolenBases;
            line.CaughtStealing = stats.CaughtStealing;
            line.SacrificeFlies = stats.SacrificeFlies;
            line.SacrificeHits = stats.SacrificeHits;
            line.HitIntoDoublePlays = stats.HitIntoDoublePlays;
        }

        foreach (var stats in published?.Pitching ?? [])
        {
            if (!pitchingLines.Remove(stats.PlayerProviderId, out var line))
            {
                line = new PublishedPitchingLine { Game = game, Player = players[stats.PlayerProviderId] };
                db.PublishedPitchingLines.Add(line);
            }

            line.Team = ResolveTeam(game, stats.TeamProviderId, "Published pitching team");
            line.Source = stats.Source;
            line.Outs = stats.Outs;
            line.BattersFaced = stats.BattersFaced;
            line.Hits = stats.Hits;
            line.Runs = stats.Runs;
            line.EarnedRuns = stats.EarnedRuns;
            line.Walks = stats.Walks;
            line.HitByPitch = stats.HitByPitch;
            line.Strikeouts = stats.Strikeouts;
            line.HomeRuns = stats.HomeRuns;
        }

        // Leftovers are stale for the same reasons the derived ones are.
        db.PublishedBattingLines.RemoveRange(battingLines.Values);
        db.PublishedPitchingLines.RemoveRange(pitchingLines.Values);
    }

    /// <summary>
    /// Matches a provider team id to the game's teams — never by side alone, so a
    /// mismatched payload fails loudly instead of attributing rows to the wrong team.
    /// </summary>
    private static Team ResolveTeam(Game game, string providerTeamId, string subject)
    {
        if (game.AwayTeam!.ProviderId == providerTeamId)
            return game.AwayTeam;
        if (game.HomeTeam!.ProviderId == providerTeamId)
            return game.HomeTeam;
        throw new InvalidOperationException(
            $"{subject} '{providerTeamId}' does not match either team of game '{game.ProviderId}'.");
    }

    private void UpsertTeam(
        Game game,
        Team team,
        BoxscoreTeam entry,
        Dictionary<string, Player> players,
        Dictionary<int, Linescore> linescores,
        Dictionary<string, BattingLine> battingLines,
        Dictionary<string, PitchingLine> pitchingLines,
        Dictionary<string, FieldingLine> fieldingLines)
    {
        // Boxscores carry real franchise names more reliably than the games index does.
        if (TeamNames.ShouldReplace(team.Name, entry.Name))
            team.Name = entry.Name;

        UpsertLinescore(game, team, entry, linescores);

        foreach (var entryPlayer in entry.Players)
        {
            var player = UpsertPlayer(players, entryPlayer);
            UpsertBattingLine(game, team, player, entryPlayer, battingLines);
            UpsertPitchingLine(game, team, player, entryPlayer, pitchingLines);
            UpsertFieldingLine(game, team, player, entryPlayer, fieldingLines);
        }
    }

    private void UpsertLinescore(Game game, Team team, BoxscoreTeam entry, Dictionary<int, Linescore> linescores)
    {
        if (!linescores.TryGetValue(team.Id, out var linescore))
        {
            linescore = new Linescore { Game = game, Team = team };
            db.Linescores.Add(linescore);
        }

        linescore.InningRuns = entry.InningRuns.ToList();
        linescore.Runs = entry.Runs;
        linescore.Hits = entry.Hits;
        linescore.Errors = entry.Errors;
    }

    private Player UpsertPlayer(Dictionary<string, Player> players, BoxscorePlayer entry)
    {
        if (!players.TryGetValue(entry.PlayerId, out var player))
        {
            // Her own page until CanonicalPlayers, which the aggregator runs next, says
            // whether an earlier id of hers already has one.
            player = new Player { ProviderId = entry.PlayerId, CanonicalProviderId = entry.PlayerId };
            db.Players.Add(player);
            players.Add(entry.PlayerId, player);
        }

        if (entry.Name.Length > 0)
            player.Name = entry.Name;
        if (entry.Uniform.Length > 0)
            player.Uniform = entry.Uniform;
        if (entry.Bats.Length > 0)
            player.Bats = entry.Bats;
        if (entry.Throws.Length > 0)
            player.Throws = entry.Throws;
        return player;
    }

    private void UpsertBattingLine(
        Game game, Team team, Player player, BoxscorePlayer entry, Dictionary<string, BattingLine> existing)
    {
        if (entry.Batting is not { } batting)
            return; // No batting line in the newest snapshot; any stale one stays for removal.

        // Removing the matched line from the dictionary marks it live; leftovers get deleted.
        if (!existing.Remove(entry.PlayerId, out var line))
        {
            line = new BattingLine { Game = game, Player = player };
            db.BattingLines.Add(line);
        }

        line.Team = team;
        line.Position = entry.Position;
        line.LineupSpot = entry.LineupSpot;
        line.EntryOrder = entry.EntryOrder;
        line.AtBats = batting.AtBats;
        line.Runs = batting.Runs;
        line.Hits = batting.Hits;
        line.Doubles = batting.Doubles;
        line.Triples = batting.Triples;
        line.HomeRuns = batting.HomeRuns;
        line.RunsBattedIn = batting.RunsBattedIn;
        line.Walks = batting.Walks;
        line.HitByPitch = batting.HitByPitch;
        line.Strikeouts = batting.Strikeouts;
        line.StolenBases = batting.StolenBases;
        line.CaughtStealing = batting.CaughtStealing;
        line.SacrificeFlies = batting.SacrificeFlies;
        line.SacrificeHits = batting.SacrificeHits;
        line.HitIntoDoublePlays = batting.HitIntoDoublePlays;
    }

    /// <summary>
    /// The official fielding line, stored as it arrives. There is no derived counterpart
    /// to reconcile it against and no quarantine to hold it back — see
    /// <see cref="FieldingLine"/> for why fielding is taken rather than rebuilt.
    /// </summary>
    private void UpsertFieldingLine(
        Game game, Team team, Player player, BoxscorePlayer entry, Dictionary<string, FieldingLine> existing)
    {
        // No fielding block at all, which the provider has not yet sent for a carded
        // player — a designated hitter gets a zeroed one. Distinct from that zeroed line
        // on purpose: absent is "the provider said nothing", zeroed is "she was out there
        // and had no chance", and only the second is a fact worth a row.
        if (entry.Fielding is not { } fielding)
            return;

        if (!existing.Remove(entry.PlayerId, out var line))
        {
            line = new FieldingLine { Game = game, Player = player };
            db.FieldingLines.Add(line);
        }

        line.Team = team;
        line.Position = entry.Position;
        line.Putouts = fielding.Putouts;
        line.Assists = fielding.Assists;
        line.Errors = fielding.Errors;
        line.DoublePlays = fielding.DoublePlays;
        line.StolenBasesAllowed = fielding.StolenBasesAllowed;
        line.CaughtStealingBy = fielding.CaughtStealingBy;
        line.PassedBalls = fielding.PassedBalls;
        line.CatcherInterference = fielding.CatcherInterference;
    }

    private async Task UpsertPlaysAsync(Game game, BoxscorePayload payload, CancellationToken cancellationToken)
    {
        var existing = await db.Plays.Include(p => p.Pitches).Where(p => p.GameId == game.Id)
            .ToDictionaryAsync(p => p.Sequence, cancellationToken);

        foreach (var entry in payload.Plays)
        {
            // Matched plays leave the dictionary; leftovers are stale and get deleted.
            if (!existing.Remove(entry.Sequence, out var play))
            {
                play = new Play { Game = game, Sequence = entry.Sequence };
                db.Plays.Add(play);
            }

            var battingTeam = ResolveTeam(game, entry.BattingTeamId, $"Play {entry.Sequence} batting team");

            // The pitch rows unpack the code string; rebuild them only when it changes.
            if (play.PitchSequence != entry.PitchSequence)
            {
                db.Pitches.RemoveRange(play.Pitches);
                play.Pitches = entry.PitchSequence
                    .Select((code, index) => new Pitch { Play = play, Sequence = index + 1, Code = code.ToString() })
                    .ToList();
            }

            play.Team = battingTeam;
            play.Inning = entry.Inning;
            play.Half = entry.Half;
            play.BatterName = entry.BatterName;
            play.PitcherName = entry.PitcherName;
            play.Outs = entry.Outs;
            play.RunnerOnFirst = entry.RunnerOnFirst;
            play.RunnerOnSecond = entry.RunnerOnSecond;
            play.RunnerOnThird = entry.RunnerOnThird;
            play.Narrative = entry.Narrative;
            play.EventType = entry.EventType;
            play.IsHit = entry.IsHit;
            play.IsScoringPlay = entry.IsScoringPlay;
            play.RunsScored = entry.RunsScored;
            play.PitchSequence = entry.PitchSequence;
            play.Balls = entry.Balls;
            play.Strikes = entry.Strikes;
            play.Fouls = entry.Fouls;
        }

        // Plays the newest snapshot no longer contains are stale corrections.
        foreach (var stale in existing.Values)
            db.Pitches.RemoveRange(stale.Pitches);
        db.Plays.RemoveRange(existing.Values);
    }

    /// <summary>
    /// Ingests one archived page of <c>GET /v1/games/{id}/activity</c> — the complete
    /// TrackMan list, of which the boxscore embed holds at most the newest 200. Nothing
    /// but the tracking rows is touched: this payload carries no stats, so it never
    /// stamps <see cref="Game.BoxscoreSnapshotKey"/> or moves the game's clock.
    /// </summary>
    /// <remarks>
    /// Per page, by design. Capture archives each page of a pass as its own object with
    /// its own ledger entry, and the rows accumulate on the provider's activity id, so
    /// pages need no reassembly and may land in any order.
    /// </remarks>
    /// <param name="snapshotKey">
    /// As on <see cref="IngestAsync"/>, stamped per row — and compared per row, so a page
    /// never regresses a row a later snapshot already wrote.
    /// </param>
    public async Task IngestTrackingActivitiesAsync(
        TrackingActivityPayload payload, string snapshotKey, CancellationToken cancellationToken = default)
    {
        // Before the game lookup, not after: capture files a dated "nothing yet" for every
        // game inside a reconciliation window (they are most of this prefix), and an empty
        // list is a no-op whether or not the games index has reached that game.
        if (payload.Activities.Count == 0)
            return;

        var game = await db.Games.SingleOrDefaultAsync(g => g.ProviderId == payload.GameId, cancellationToken)
            ?? throw new InvalidOperationException(
                $"Game '{payload.GameId}' has not been ingested from the games index yet.");

        await UpsertTrackingActivitiesAsync(game, payload.Activities, snapshotKey, cancellationToken);
        await DataVersions.BumpIfChangedAsync(db, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Upserts a list of tracking activities, keyed on the provider's activity id.
    /// Accumulate-only, unlike everything else in this ingest: the boxscore embed serves
    /// at most the newest 200 activities, so one absent from a payload fell off the cap
    /// — deleting it would erase the only queryable copy of an early inning.
    /// </summary>
    private async Task UpsertTrackingActivitiesAsync(
        Game game,
        IReadOnlyList<BoxscoreTrackingActivity> activities,
        string snapshotKey,
        CancellationToken cancellationToken)
    {
        if (activities.Count == 0)
            return; // The common case: no tracking arrived, so nothing to load or write.

        var existing = await db.TrackingActivities.Where(t => t.GameId == game.Id)
            .ToDictionaryAsync(t => t.ActivityId, cancellationToken);

        foreach (var entry in activities)
        {
            if (existing.TryGetValue(entry.ActivityId, out var activity))
            {
                // Which snapshot is newer is decided by the Archive key, not by the
                // provider's clock: reconciliation leaves source_updated_at untouched
                // (caveat 20), so two snapshots days apart can carry the same one. The
                // capture stamp in the key is monotonic, which the clock is not — but it
                // is the *filename* that carries it, and these rows come from two prefixes
                // (rest/boxscore/ and rest/activity/), so the whole key cannot be compared.
                if (ArchiveKeys.CompareCaptureOrder(snapshotKey, activity.SnapshotKey) < 0)
                    continue;
            }
            else
            {
                activity = new TrackingActivity { Game = game, ActivityId = entry.ActivityId };
                db.TrackingActivities.Add(activity);
                existing.Add(entry.ActivityId, activity);
            }

            activity.TrackingSource = entry.TrackingSource;
            activity.SessionId = entry.SessionId;
            activity.PlayId = entry.PlayId;
            activity.EventType = entry.EventType;
            activity.Kind = entry.Kind;
            activity.Sequence = entry.Sequence;
            activity.OccurredAt = entry.OccurredAt;
            activity.Inning = entry.Inning;
            activity.Half = entry.Half;
            activity.PitcherProviderId = entry.PitcherProviderId;
            activity.BatterProviderId = entry.BatterProviderId;
            activity.TrackingPitcherId = entry.TrackingPitcherId;
            activity.TrackingBatterId = entry.TrackingBatterId;
            activity.PitcherName = entry.PitcherName;
            activity.BatterName = entry.BatterName;
            activity.PitchType = entry.PitchType;
            activity.HitType = entry.HitType;
            activity.ReleaseSpeed = entry.ReleaseSpeed;
            activity.SpinRateRpm = entry.SpinRateRpm;
            activity.Extension = entry.Extension;
            activity.VerticalBreak = entry.VerticalBreak;
            activity.HorizontalBreak = entry.HorizontalBreak;
            activity.PlateLocationHeight = entry.PlateLocationHeight;
            activity.PlateLocationSide = entry.PlateLocationSide;
            activity.ExitSpeed = entry.ExitSpeed;
            activity.LaunchAngleDeg = entry.LaunchAngleDeg;
            activity.HorizontalAngleDeg = entry.HorizontalAngleDeg;
            activity.Distance = entry.Distance;
            activity.SpeedUnit = entry.SpeedUnit;
            activity.DistanceUnit = entry.DistanceUnit;

            // Per row rather than the game's wholesale key: this row keeps holding these
            // values after newer snapshots whose lists no longer contain it.
            activity.SnapshotKey = snapshotKey;
        }
    }

    private void UpsertPitchingLine(
        Game game, Team team, Player player, BoxscorePlayer entry, Dictionary<string, PitchingLine> existing)
    {
        if (entry.Pitching is not { } pitching)
            return;

        if (!existing.Remove(entry.PlayerId, out var line))
        {
            line = new PitchingLine { Game = game, Player = player };
            db.PitchingLines.Add(line);
        }

        line.Team = team;
        line.AppearanceOrder = pitching.AppearanceOrder;
        line.InningsPitched = pitching.InningsPitched;
        line.BattersFaced = pitching.BattersFaced;
        line.Hits = pitching.Hits;
        line.Runs = pitching.Runs;
        line.EarnedRuns = pitching.EarnedRuns;
        line.Walks = pitching.Walks;
        line.HitByPitch = pitching.HitByPitch;
        line.Strikeouts = pitching.Strikeouts;
        line.HomeRuns = pitching.HomeRuns;
    }
}
