using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

/// <summary>
/// Recomputes the season aggregates in full after every boxscore ingest — the dataset is
/// ~32 games a season, so full recomputation beats incremental bookkeeping. Only games the
/// provider flags as counting toward standings contribute, matching the standings
/// computation.
/// <para>
/// Batting and pitching are summed from the <em>derived</em> per-game lines, so a
/// quarantined game is excluded structurally: it has no derived lines to aggregate.
/// Fielding is summed from the <em>official</em> ones, because there is no fielding
/// derivation and never will be from this feed — which is why it needs its own finality
/// gate and why a quarantine does not reach it. See <see cref="RecomputeFieldingAsync"/>.
/// </para>
/// </summary>
public sealed class SeasonAggregator(WpblDbContext db)
{
    public async Task RecomputeAsync(CancellationToken cancellationToken = default)
    {
        await RecomputeBattingAsync(cancellationToken);
        await RecomputePitchingAsync(cancellationToken);
        await RecomputeFieldingAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Fielding, summed from the <em>official</em> per-game lines — the one season total
    /// on this site not built from a derivation, because fielding is taken and not
    /// rebuilt (see <see cref="FieldingLine"/>). Two consequences follow from that, and
    /// both are deliberate:
    /// <list type="bullet">
    /// <item>A quarantined game still contributes. The other two are filtered
    /// structurally, by a derived line that a quarantine deleted; there is no such row
    /// here to be missing, and nothing to withhold when nothing was ours to prove.</item>
    /// <item>Finality has to be asked for. The derived lines only ever exist for a final
    /// game, so their aggregates got the gate free; official lines are written from the
    /// first in-progress snapshot, and without this a game would accumulate into a season
    /// total while it was still being played.</item>
    /// </list>
    /// </summary>
    private async Task RecomputeFieldingAsync(CancellationToken cancellationToken)
    {
        var loaded = await db.FieldingLines
            .Include(l => l.Game)
            .Where(l => l.Game!.CountsInStandings)
            .OrderBy(l => l.Game!.ScheduledStart).ThenBy(l => l.GameId)
            .ToListAsync(cancellationToken);

        // In memory: a status is a prefix of a string the provider writes, not something
        // the database can be asked about. The predicate is Game's own, so the fielding
        // game log on the player page cannot drift from the total it sits under.
        var lines = loaded.Where(l => l.Game!.CountsTowardSeasonTotals).ToList();

        var existing = await db.SeasonFieldingLines
            .ToDictionaryAsync(l => (l.SeasonId, l.PlayerId), cancellationToken);

        foreach (var group in lines.GroupBy(l => (l.Game!.SeasonId, l.PlayerId)))
        {
            if (!existing.Remove(group.Key, out var season))
            {
                season = new SeasonFieldingLine { SeasonId = group.Key.SeasonId, PlayerId = group.Key.PlayerId };
                db.SeasonFieldingLines.Add(season);
            }

            season.TeamId = group.Last().TeamId;
            season.Positions = PositionsPlayed(group);
            season.Games = group.Count();
            season.Putouts = group.Sum(l => l.Putouts);
            season.Assists = group.Sum(l => l.Assists);
            season.Errors = group.Sum(l => l.Errors);

            // These four are charged to every player involved rather than split between
            // them (api-recon caveat 38), so they do not sum across a team's players.
            // Down one player's own season they sum exactly like the rest.
            season.DoublePlays = group.Sum(l => l.DoublePlays);
            season.StolenBasesAllowed = group.Sum(l => l.StolenBasesAllowed);
            season.CaughtStealingBy = group.Sum(l => l.CaughtStealingBy);
            season.PassedBalls = group.Sum(l => l.PassedBalls);
            season.CatcherInterference = group.Sum(l => l.CatcherInterference);
        }

        db.SeasonFieldingLines.RemoveRange(existing.Values);
    }

    /// <summary>
    /// Every position she played, most games first. The provider already slash-joins a
    /// player who moved during a game ("p/cf"), so the parts are split back out and
    /// counted individually — a pitcher who finished one game in centre reads "p/cf"
    /// rather than owning a single position of that name. Ties keep first-appearance
    /// order, which is chronological across games and the provider's own within one, so
    /// the common single-game case comes back out exactly as it went in.
    /// <para>
    /// Kept in the provider's lower case like <see cref="FieldingLine.Position"/> itself:
    /// a scorecard prints P/CF and <c>Display.PositionLabel</c> is where that happens.
    /// </para>
    /// </summary>
    private static string PositionsPlayed(IEnumerable<FieldingLine> lines) =>
        string.Join("/", lines
            .SelectMany(l => l.Position.Split('/', StringSplitOptions.RemoveEmptyEntries))
            .Select((position, index) => (Position: position, Index: index))
            .GroupBy(entry => entry.Position)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Min(entry => entry.Index))
            .Select(group => group.Key));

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
