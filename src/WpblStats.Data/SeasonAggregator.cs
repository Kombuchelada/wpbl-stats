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
/// The player in that key is the woman, not the id: every id the feed minted her (a
/// trade, a postseason) is grouped under her canonical player (<see cref="CanonicalPlayers"/>,
/// issue #227), so each table holds one row per woman per phase, and every reader of them —
/// the boards, the leaders, qualification — sees her whole phase in one line without
/// knowing she had two ids. Her row's team is the club of her latest game in the family,
/// which for a traded player is the one she plays for now. The per-game lines underneath
/// keep the provider's ids: reconciliation, derivation and attribution are about what the
/// feed said, and it said two players. The sums themselves are <see cref="SeasonLineSums"/>'s.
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
        // First, because the totals are keyed by it: a new id of hers that arrived in the
        // box score just ingested is folded into her canonical player's line on this pass,
        // not the next.
        var canonicalOf = await CanonicalPlayers.AssignAsync(db, cancellationToken);

        await RecomputeBattingAsync(canonicalOf, cancellationToken);
        await RecomputePitchingAsync(canonicalOf, cancellationToken);
        await RecomputeFieldingAsync(canonicalOf, cancellationToken);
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
    private async Task RecomputeFieldingAsync(
        IReadOnlyDictionary<int, int> canonicalOf, CancellationToken cancellationToken)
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

        foreach (var group in lines.GroupBy(l => (l.Game!.SeasonId, l.Game!.Phase, PlayerId: canonicalOf[l.PlayerId])))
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

            SeasonLineSums.Sum(season, group.ToList());
        }

        db.SeasonFieldingLines.RemoveRange(existing.Values);
    }

    private async Task RecomputeBattingAsync(
        IReadOnlyDictionary<int, int> canonicalOf, CancellationToken cancellationToken)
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

        foreach (var group in lines.GroupBy(l => (l.Game!.SeasonId, l.Game!.Phase, PlayerId: canonicalOf[l.PlayerId])))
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

            SeasonLineSums.Sum(season, group.ToList());
        }

        db.SeasonBattingLines.RemoveRange(existing.Values);
    }

    private async Task RecomputePitchingAsync(
        IReadOnlyDictionary<int, int> canonicalOf, CancellationToken cancellationToken)
    {
        var loaded = await db.PublishedPitchingLines
            .Include(l => l.Game)
            .Where(l => l.Game!.CountsInStandings)
            .OrderBy(l => l.Game!.ScheduledStart).ThenBy(l => l.GameId)
            .ToListAsync(cancellationToken);

        var lines = loaded.Where(l => l.Game!.CountsTowardSeasonTotals).ToList();

        var existing = await db.SeasonPitchingLines
            .ToDictionaryAsync(l => (l.SeasonId, l.Phase, l.PlayerId), cancellationToken);

        foreach (var group in lines.GroupBy(l => (l.Game!.SeasonId, l.Game!.Phase, PlayerId: canonicalOf[l.PlayerId])))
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

            SeasonLineSums.Sum(season, group.ToList());
        }

        db.SeasonPitchingLines.RemoveRange(existing.Values);
    }
}
