using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Curation;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

/// <summary>
/// Decides which of a woman's players is her canonical page, and writes it to
/// <see cref="Player.CanonicalProviderId"/> on every one of them (issue #227). The feed
/// mints her a new id when she changes team and again for the postseason (docs/api-recon.md
/// caveat 53);
/// <see cref="PlayerIdAliases"/> says which ids are the same woman, and this says which of
/// them the site calls her.
/// </summary>
/// <remarks>
/// The rule, in order:
/// <list type="number">
/// <item>The id her league record names (<see cref="DirectoryRecordKey.StatsPlayerId"/>),
/// when the site holds a player under it. That is the league's own join, and the id every
/// link to her already used before she had a canonical page.</item>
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
        var games = await GameSpansAsync(db, undecided, cancellationToken);

        var canonicalOf = new Dictionary<int, int>();
        foreach (var woman in women)
        {
            var canonical = woman.SingleOrDefault(p => p.ProviderId == woman.Key.StatsPlayerId)
                ?? woman
                    .OrderBy(p => games.TryGetValue(p.Id, out var span) ? span.First : DateTimeOffset.MaxValue)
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
    /// The number on each woman's back, keyed by her <see cref="Player.CanonicalProviderId"/>:
    /// the uniform her latest box score gave her, under whichever of her ids played it, and
    /// the league's roster jersey where no box score has given her one. Pass every id of
    /// each woman asked about.
    /// </summary>
    /// <remarks>
    /// The one answer her page's identity strip and <c>/players</c> both print, so the two
    /// cannot disagree. The feed's uniform is a fact of each id, and a traded woman changes
    /// it with her club — Diana Ibarra is 8 for New York, the id her page is, and 6 for Los
    /// Angeles — so her page's own id would print a number she no longer wears beside the
    /// club she wears it for. Ties go to her canonical player, which is also every woman the
    /// feed knows by one id: only a woman with several needs her games dated.
    /// </remarks>
    public static async Task<IReadOnlyDictionary<string, string>> NumbersAsync(
        WpblDbContext db, IReadOnlyCollection<Player> players, CancellationToken cancellationToken = default)
    {
        var women = players.GroupBy(p => p.CanonicalProviderId).ToList();
        var games = await GameSpansAsync(
            db,
            women.Where(w => w.Count() > 1).SelectMany(w => w).Select(p => p.Id).ToList(),
            cancellationToken);

        return women.ToDictionary(
            woman => woman.Key,
            woman =>
            {
                var current = woman
                    .OrderByDescending(p => games.TryGetValue(p.Id, out var span) ? span.Latest : DateTimeOffset.MinValue)
                    .ThenBy(p => p.ProviderId == p.CanonicalProviderId ? 0 : 1)
                    .First();
                return current.Uniform.Length > 0 ? current.Uniform : current.LeagueJersey;
            });
    }

    /// <summary>
    /// Each player's earliest and latest scheduled start over her official lines in all
    /// three families. A game with no start yet counts as no game; a player with none is
    /// absent.
    /// </summary>
    private static async Task<Dictionary<int, (DateTimeOffset First, DateTimeOffset Latest)>> GameSpansAsync(
        WpblDbContext db, IReadOnlyCollection<int> playerIds, CancellationToken cancellationToken)
    {
        if (playerIds.Count == 0)
            return [];

        var spans = await db.BattingLines.AsNoTracking()
            .Where(l => playerIds.Contains(l.PlayerId))
            .Select(l => new { l.PlayerId, l.Game!.ScheduledStart })
            .Concat(db.PitchingLines.AsNoTracking()
                .Where(l => playerIds.Contains(l.PlayerId))
                .Select(l => new { l.PlayerId, l.Game!.ScheduledStart }))
            .Concat(db.FieldingLines.AsNoTracking()
                .Where(l => playerIds.Contains(l.PlayerId))
                .Select(l => new { l.PlayerId, l.Game!.ScheduledStart }))
            .Where(l => l.ScheduledStart != null)
            .GroupBy(l => l.PlayerId)
            .Select(g => new { PlayerId = g.Key, First = g.Min(l => l.ScheduledStart), Latest = g.Max(l => l.ScheduledStart) })
            .ToListAsync(cancellationToken);

        return spans.ToDictionary(s => s.PlayerId, s => (s.First!.Value, s.Latest!.Value));
    }
}
