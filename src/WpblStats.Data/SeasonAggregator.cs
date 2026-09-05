using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

/// <summary>
/// Recomputes the season aggregates in full after every boxscore ingest — the dataset is
/// ~32 games a season, so full recomputation beats incremental bookkeeping. Only games the
/// provider flags as counting toward standings contribute, matching the standings
/// computation.
/// <para>
/// All three families are summed from per-game lines the site publishes, and none of them
/// is filtered by whether a derivation succeeded. Batting and pitching read
/// <see cref="PublishedBattingLine"/> and <see cref="PublishedPitchingLine"/>, whose rows
/// are the derivation's where reconciliation proved it and the league's where it could not
/// (ADR-0011); fielding reads the official lines directly, because there is no fielding
/// derivation and never will be from this feed. A quarantined game therefore contributes
/// to every total here, which it did not before ADR-0011 — what varies is which record
/// each line came from, and that is <c>PublishedLines.Choose</c>'s to decide, once, at
/// ingest.
/// </para>
/// <para>
/// The consequence is that all three need <see cref="Game.CountsTowardSeasonTotals"/>
/// asked for explicitly. Batting and pitching used to inherit finality: the derived lines
/// only ever exist for a final game, so a filter on <see cref="Game.CountsInStandings"/>
/// was enough.
/// A published line is written under the same finality rule at ingest, but the rule now
/// lives there rather than in the shape of the data, and <see cref="Game.Status"/> comes
/// from the games index while the lines come from a box score — two different ingest runs,
/// which can disagree until the second catches up. See <see cref="RecomputeFieldingAsync"/>
/// for the gate all three now share.
/// </para>
/// <para>
/// All three also group on the game's <see cref="Game.Phase"/> alongside its season and
/// the player, and write one row per player per phase (ADR-0012, issue #213). That is the
/// grouping and not a filter on purpose: this class is the only writer of the three season
/// tables, so summing a postseason game into a regular-season total is not something it
/// declines to do — it is a row shape the unique key refuses. The figures are untouched by
/// it. A postseason slugging percentage is computed identically to a regular-season one,
/// and nothing below reads the phase except the key it is grouped into.
/// </para>
/// <para>
/// The cost is stated in <see cref="GamesIndexIngestor"/> rather than here, because that is
/// where it lands: aggregates recompute on boxscore ingest and a phase is written at
/// games-index ingest, so a game the date backstop called regular and a later snapshot
/// calls postseason has to trigger this directly or leave a total spanning two phases
/// behind it.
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
    /// Fielding, summed from the <em>official</em> per-game lines — the one season total on
    /// this site read straight off the league's record, because fielding is taken and not
    /// rebuilt (see <see cref="FieldingLine"/>). Two consequences follow, and both are
    /// deliberate:
    /// <list type="bullet">
    /// <item>A quarantined game still contributes, and nothing here withholds when nothing
    /// was ours to prove. ADR-0011 made that the rule for the other two families as well,
    /// which is why this stopped being the exception it was written as.</item>
    /// <item>Finality has to be asked for. Official lines are written from a game's first
    /// in-progress snapshot, so without this a game would accumulate into a season total
    /// while it was still being played. Batting and pitching now ask the same question for
    /// their own reason — see the class comment — and the shape below is the one they
    /// reuse: load on <see cref="Game.CountsInStandings"/>, which the database can be
    /// asked, then filter in memory on <see cref="Game.CountsTowardSeasonTotals"/>, which
    /// it cannot.</item>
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
            .ToDictionaryAsync(l => (l.SeasonId, l.Phase, l.PlayerId), cancellationToken);

        foreach (var group in lines.GroupBy(l => (l.Game!.SeasonId, l.Game!.Phase, l.PlayerId)))
        {
            if (!existing.Remove(group.Key, out var season))
            {
                season = new SeasonFieldingLine
                {
                    SeasonId = group.Key.SeasonId,
                    Phase = group.Key.Phase,
                    PlayerId = group.Key.PlayerId,
                };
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
        var loaded = await db.PublishedBattingLines
            .Include(l => l.Game)
            .Where(l => l.Game!.CountsInStandings)
            .OrderBy(l => l.Game!.ScheduledStart).ThenBy(l => l.GameId)
            .ToListAsync(cancellationToken);

        // Fielding's gate, for fielding's reason applied one table over: see the class
        // comment. In memory because a status is a prefix of a string the provider writes.
        var lines = loaded.Where(l => l.Game!.CountsTowardSeasonTotals).ToList();

        var existing = await db.SeasonBattingLines
            .ToDictionaryAsync(l => (l.SeasonId, l.Phase, l.PlayerId), cancellationToken);

        foreach (var group in lines.GroupBy(l => (l.Game!.SeasonId, l.Game!.Phase, l.PlayerId)))
        {
            if (!existing.Remove(group.Key, out var season))
            {
                season = new SeasonBattingLine
                {
                    SeasonId = group.Key.SeasonId,
                    Phase = group.Key.Phase,
                    PlayerId = group.Key.PlayerId,
                };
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
        var loaded = await db.PublishedPitchingLines
            .Include(l => l.Game)
            .Where(l => l.Game!.CountsInStandings)
            .OrderBy(l => l.Game!.ScheduledStart).ThenBy(l => l.GameId)
            .ToListAsync(cancellationToken);

        var lines = loaded.Where(l => l.Game!.CountsTowardSeasonTotals).ToList();

        var existing = await db.SeasonPitchingLines
            .ToDictionaryAsync(l => (l.SeasonId, l.Phase, l.PlayerId), cancellationToken);

        foreach (var group in lines.GroupBy(l => (l.Game!.SeasonId, l.Game!.Phase, l.PlayerId)))
        {
            if (!existing.Remove(group.Key, out var season))
            {
                season = new SeasonPitchingLine
                {
                    SeasonId = group.Key.SeasonId,
                    Phase = group.Key.Phase,
                    PlayerId = group.Key.PlayerId,
                };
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
