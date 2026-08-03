using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;
using WpblStats.Core.Presto;

namespace WpblStats.Data;

/// <summary>
/// Upserts a boxscore snapshot — players, per-player game lines, and linescores — keyed on
/// provider ids. Idempotent: re-ingesting the same payload changes nothing, and a snapshot
/// older than what the game already carries (per the provider's <c>source_updated_at</c>)
/// never regresses it. The newest snapshot wins wholesale: lines it no longer contains are
/// deleted, so post-hoc corrections replace stale rows instead of leaving them behind.
/// </summary>
public sealed class BoxscoreIngestor(WpblDbContext db)
{
    public async Task IngestAsync(BoxscorePayload payload, CancellationToken cancellationToken = default)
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

        // Out-of-order snapshot; the provider's per-game clock decides which state is
        // newest, and an unstamped snapshot never overrides a stamped one.
        if (game.BoxscoreUpdatedAt is not null &&
            !(payload.SourceUpdatedAt >= game.BoxscoreUpdatedAt))
            return;

        var players = await db.Players.ToDictionaryAsync(p => p.ProviderId, cancellationToken);
        var linescores = await db.Linescores.Where(l => l.GameId == game.Id)
            .ToDictionaryAsync(l => l.TeamId, cancellationToken);
        var battingLines = await db.BattingLines.Include(l => l.Player).Where(l => l.GameId == game.Id)
            .ToDictionaryAsync(l => l.Player!.ProviderId, cancellationToken);
        var pitchingLines = await db.PitchingLines.Include(l => l.Player).Where(l => l.GameId == game.Id)
            .ToDictionaryAsync(l => l.Player!.ProviderId, cancellationToken);

        UpsertTeam(game, ResolveTeam(game, payload.AwayTeam), payload.AwayTeam, players, linescores, battingLines, pitchingLines);
        UpsertTeam(game, ResolveTeam(game, payload.HomeTeam), payload.HomeTeam, players, linescores, battingLines, pitchingLines);

        // Lines the newest snapshot no longer contains are stale corrections.
        db.BattingLines.RemoveRange(battingLines.Values);
        db.PitchingLines.RemoveRange(pitchingLines.Values);

        game.BoxscoreUpdatedAt = payload.SourceUpdatedAt ?? game.BoxscoreUpdatedAt;
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Matches the payload team to the game's teams by provider id — never by side alone,
    /// so a mismatched payload fails loudly instead of attributing lines to the wrong team.
    /// </summary>
    private static Team ResolveTeam(Game game, BoxscoreTeam entry)
    {
        if (game.AwayTeam!.ProviderId == entry.TeamId)
            return game.AwayTeam;
        if (game.HomeTeam!.ProviderId == entry.TeamId)
            return game.HomeTeam;
        throw new InvalidOperationException(
            $"Boxscore team '{entry.TeamId}' does not match either team of game '{game.ProviderId}'.");
    }

    private void UpsertTeam(
        Game game,
        Team team,
        BoxscoreTeam entry,
        Dictionary<string, Player> players,
        Dictionary<int, Linescore> linescores,
        Dictionary<string, BattingLine> battingLines,
        Dictionary<string, PitchingLine> pitchingLines)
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
            player = new Player { ProviderId = entry.PlayerId };
            db.Players.Add(player);
            players.Add(entry.PlayerId, player);
        }

        if (entry.Name.Length > 0)
            player.Name = entry.Name;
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
        line.RunsBattedIn = batting.RunsBattedIn;
        line.Walks = batting.Walks;
        line.Strikeouts = batting.Strikeouts;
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
        line.Hits = pitching.Hits;
        line.Runs = pitching.Runs;
        line.EarnedRuns = pitching.EarnedRuns;
        line.Walks = pitching.Walks;
        line.Strikeouts = pitching.Strikeouts;
    }
}
