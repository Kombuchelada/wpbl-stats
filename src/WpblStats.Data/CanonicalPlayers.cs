using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Curation;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

/// <summary>
/// Decides which of a woman's players is her canonical page, and writes it to
/// <see cref="Player.CanonicalProviderId"/> on every one of them (issue #227). The feed
/// mints her a new id when she changes team and again for the postseason;
/// <see cref="PlayerIdAliases"/> says which ids are the same woman, and this says which of
/// them the site calls her.
/// </summary>
/// <remarks>
/// The rule, in order:
/// <list type="number">
/// <item>The id her league record names (<see cref="DirectoryRecordKey.StatsPlayerId"/>),
/// when the site holds a player under it. That is the league's own join, and the id every
/// link to her already used before the merge.</item>
/// <item>Otherwise the id of hers with the earliest game, over her official batting,
/// pitching and fielding lines — her regular-season id, for the four signed women whose
/// record names no id at all. Earliest because it is the one that stays put: a later id
/// arriving cannot move her page, where a rule that picked the latest would move it at
/// every trade and every postseason.</item>
/// <item>Ties, and players with no lines, by ordinal provider id — arbitrary, but the
/// same answer every run.</item>
/// </list>
/// Recomputed in full every time rather than stored once at creation, for the
/// aggregator's reason: it depends only on the static alias table, the player rows and
/// the dates of their games, all of which are small, and a full pass is the one that
/// cannot drift. <see cref="SeasonAggregator"/> runs it first, so the season totals are
/// always keyed by the canonical player this pass chose.
/// </remarks>
public static class CanonicalPlayers
{
    /// <summary>
    /// Assigns every player's <see cref="Player.CanonicalProviderId"/>, tracked and unsaved,
    /// and returns each player's database id mapped to her canonical player's.
    /// </summary>
    public static async Task<IReadOnlyDictionary<int, int>> AssignAsync(
        WpblDbContext db, CancellationToken cancellationToken = default)
    {
        var players = await db.Players.ToListAsync(cancellationToken);
        var women = players
            .GroupBy(p => PlayerIdAliases.DirectoryKeyFor(p.ProviderId))
            .ToList();

        // Only a woman with more than one id and none her record names needs her games
        // dated — the four signed women whose record names no id, and anyone whose named
        // id the site has never seen play — so three small queries for them, not a pass
        // over every line in the season.
        var undecided = women
            .Where(w => w.Count() > 1 && !w.Any(p => p.ProviderId == w.Key.StatsPlayerId))
            .SelectMany(w => w)
            .Select(p => p.Id)
            .ToList();
        var firstGames = await FirstGamesAsync(db, undecided, cancellationToken);

        var canonicalOf = new Dictionary<int, int>();
        foreach (var woman in women)
        {
            var canonical = woman.SingleOrDefault(p => p.ProviderId == woman.Key.StatsPlayerId)
                ?? woman
                    .OrderBy(p => firstGames.TryGetValue(p.Id, out var first) ? first : DateTimeOffset.MaxValue)
                    .ThenBy(p => p.ProviderId, StringComparer.Ordinal)
                    .First();

            foreach (var player in woman)
            {
                player.CanonicalProviderId = canonical.ProviderId;
                canonicalOf[player.Id] = canonical.Id;
            }
        }

        return canonicalOf;
    }

    /// <summary>
    /// Each player's earliest scheduled start over her official lines in all three
    /// families. A game with no start yet sorts as if it had none.
    /// </summary>
    private static async Task<Dictionary<int, DateTimeOffset>> FirstGamesAsync(
        WpblDbContext db, IReadOnlyCollection<int> playerIds, CancellationToken cancellationToken)
    {
        var firstGames = new Dictionary<int, DateTimeOffset>();
        if (playerIds.Count == 0)
            return firstGames;

        var starts = await db.BattingLines
            .Where(l => playerIds.Contains(l.PlayerId) && l.Game!.ScheduledStart != null)
            .Select(l => new { l.PlayerId, Start = l.Game!.ScheduledStart!.Value })
            .ToListAsync(cancellationToken);
        starts.AddRange(await db.PitchingLines
            .Where(l => playerIds.Contains(l.PlayerId) && l.Game!.ScheduledStart != null)
            .Select(l => new { l.PlayerId, Start = l.Game!.ScheduledStart!.Value })
            .ToListAsync(cancellationToken));
        starts.AddRange(await db.FieldingLines
            .Where(l => playerIds.Contains(l.PlayerId) && l.Game!.ScheduledStart != null)
            .Select(l => new { l.PlayerId, Start = l.Game!.ScheduledStart!.Value })
            .ToListAsync(cancellationToken));

        foreach (var start in starts)
        {
            if (!firstGames.TryGetValue(start.PlayerId, out var first) || start.Start < first)
                firstGames[start.PlayerId] = start.Start;
        }

        return firstGames;
    }
}
