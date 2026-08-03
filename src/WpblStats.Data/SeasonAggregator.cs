using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

/// <summary>
/// Recomputes the season batting and pitching aggregates in full from derived per-game
/// lines. Runs after every boxscore ingest — the dataset is ~32 games a season, so full
/// recomputation beats incremental bookkeeping. Quarantined games are excluded
/// structurally: they have no derived lines to aggregate. Only games the provider flags
/// as counting toward standings contribute, matching the standings computation.
/// </summary>
public sealed class SeasonAggregator(WpblDbContext db)
{
    public async Task RecomputeAsync(CancellationToken cancellationToken = default)
    {
        await RecomputeBattingAsync(cancellationToken);
        await RecomputePitchingAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task RecomputeBattingAsync(CancellationToken cancellationToken)
    {
        var lines = await db.DerivedBattingLines
            .Include(l => l.Game)
            .Where(l => l.Game!.CountsInStandings)
            .OrderBy(l => l.Game!.ScheduledStart).ThenBy(l => l.GameId)
            .ToListAsync(cancellationToken);
        var existing = await db.SeasonBattingLines
            .ToDictionaryAsync(l => (l.SeasonId, l.PlayerId), cancellationToken);

        foreach (var group in lines.GroupBy(l => (l.Game!.SeasonId, l.PlayerId)))
        {
            if (!existing.Remove(group.Key, out var season))
            {
                season = new SeasonBattingLine { SeasonId = group.Key.SeasonId, PlayerId = group.Key.PlayerId };
                db.SeasonBattingLines.Add(season);
            }

            season.TeamId = group.Last().TeamId;
            season.Games = group.Count();
            season.PlateAppearances = group.Sum(l => l.PlateAppearances);
            season.AtBats = group.Sum(l => l.AtBats);
            season.Runs = group.Sum(l => l.Runs);
            season.Hits = group.Sum(l => l.Hits);
            season.Doubles = group.Sum(l => l.Doubles);
            season.Triples = group.Sum(l => l.Triples);
            season.HomeRuns = group.Sum(l => l.HomeRuns);
            season.RunsBattedIn = group.Sum(l => l.RunsBattedIn);
            season.Walks = group.Sum(l => l.Walks);
            season.HitByPitch = group.Sum(l => l.HitByPitch);
            season.Strikeouts = group.Sum(l => l.Strikeouts);
            season.StolenBases = group.Sum(l => l.StolenBases);
            season.CaughtStealing = group.Sum(l => l.CaughtStealing);
            season.SacrificeFlies = group.Sum(l => l.SacrificeFlies);
            season.SacrificeHits = group.Sum(l => l.SacrificeHits);
            season.HitIntoDoublePlays = group.Sum(l => l.HitIntoDoublePlays);
        }

        db.SeasonBattingLines.RemoveRange(existing.Values);
    }

    private async Task RecomputePitchingAsync(CancellationToken cancellationToken)
    {
        var lines = await db.DerivedPitchingLines
            .Include(l => l.Game)
            .Where(l => l.Game!.CountsInStandings)
            .OrderBy(l => l.Game!.ScheduledStart).ThenBy(l => l.GameId)
            .ToListAsync(cancellationToken);
        var existing = await db.SeasonPitchingLines
            .ToDictionaryAsync(l => (l.SeasonId, l.PlayerId), cancellationToken);

        foreach (var group in lines.GroupBy(l => (l.Game!.SeasonId, l.PlayerId)))
        {
            if (!existing.Remove(group.Key, out var season))
            {
                season = new SeasonPitchingLine { SeasonId = group.Key.SeasonId, PlayerId = group.Key.PlayerId };
                db.SeasonPitchingLines.Add(season);
            }

            season.TeamId = group.Last().TeamId;
            season.Games = group.Count();
            season.Outs = group.Sum(l => l.Outs);
            season.BattersFaced = group.Sum(l => l.BattersFaced);
            season.Hits = group.Sum(l => l.Hits);
            season.Runs = group.Sum(l => l.Runs);
            season.EarnedRuns = group.Sum(l => l.EarnedRuns);
            season.Walks = group.Sum(l => l.Walks);
            season.HitByPitch = group.Sum(l => l.HitByPitch);
            season.Strikeouts = group.Sum(l => l.Strikeouts);
            season.HomeRuns = group.Sum(l => l.HomeRuns);
        }

        db.SeasonPitchingLines.RemoveRange(existing.Values);
    }
}
