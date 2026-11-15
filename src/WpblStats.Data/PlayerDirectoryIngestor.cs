using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WpblStats.Core.Curation;
using WpblStats.Core.Domain;
using WpblStats.Core.League;

namespace WpblStats.Data;

/// <summary>
/// Applies a page of the league's WordPress player directory to the players the stats
/// feed already knows about, joined on <c>stats_player_id</c> → <c>Player.ProviderId</c>,
/// and on through <see cref="PlayerIdAliases"/> to every other id the feed minted for the
/// same woman. Idempotent, and it writes nothing but biography: a directory that goes
/// away, changes shape, or drops a player leaves every stat in the database untouched.
/// </summary>
/// <remarks>
/// Update-only, deliberately. The player universe is defined by who has appeared in a
/// game, which is the only thing the stats side can render; the directory also lists
/// drafted-but-unsigned players who have a Presto id and will never take an at-bat, and
/// minting rows for them would publish empty player pages and put them in the sitemap.
/// A record we can't match is counted and reported instead — that count going up is how a
/// genuinely new signing shows up before her first game.
/// </remarks>
public sealed class PlayerDirectoryIngestor(WpblDbContext db, ILogger<PlayerDirectoryIngestor>? logger = null)
{
    /// <returns>
    /// How many known players the page updated, counting each of a woman's ids, and how
    /// many records carrying a stats id reached none.
    /// </returns>
    public async Task<(int Matched, int Unmatched)> IngestAsync(
        PlayerDirectoryPayload payload, CancellationToken cancellationToken = default)
    {
        var players = await db.Players.ToDictionaryAsync(p => p.ProviderId, cancellationToken);

        // Every id a record on this page names itself. The league's own join wins over an
        // alias for the same id, whichever order the page lists the two records in.
        var namedByARecord = payload.Players
            .Select(record => record.StatsPlayerId)
            .Where(id => id.Length > 0)
            .ToHashSet(StringComparer.Ordinal);

        var matched = 0;
        var unmatched = 0;
        foreach (var record in payload.Players)
        {
            var reached = 0;
            foreach (var providerId in ProviderIdsOf(record))
            {
                if (providerId != record.StatsPlayerId && namedByARecord.Contains(providerId))
                    continue;

                if (!players.TryGetValue(providerId, out var player))
                    continue;

                Apply(record, player);
                reached++;
            }

            matched += reached;
            if (reached == 0 && record.StatsPlayerId.Length > 0)
                unmatched++;
        }

        if (unmatched > 0)
            logger?.LogInformation(
                "Player directory: {Unmatched} record(s) name a player no game has produced yet; skipped",
                unmatched);

        await DataVersions.BumpIfChangedAsync(db, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return (matched, unmatched);
    }

    /// <summary>
    /// The id the record names, then every id aliased to it — by that id, or by the slug
    /// when it names none.
    /// </summary>
    private static IEnumerable<string> ProviderIdsOf(LeaguePlayerRecord record)
    {
        if (record.StatsPlayerId.Length > 0)
        {
            yield return record.StatsPlayerId;
            foreach (var alias in PlayerIdAliases.AliasesOf(DirectoryRecordKey.ByStatsPlayerId(record.StatsPlayerId)))
                yield return alias;
        }

        if (record.Slug.Length > 0)
        {
            foreach (var alias in PlayerIdAliases.AliasesOf(DirectoryRecordKey.BySlug(record.Slug)))
                yield return alias;
        }
    }

    private static void Apply(LeaguePlayerRecord record, Player player)
    {
        player.LeagueName = record.Name;
        player.PortraitUrl = record.PortraitUrl;
        player.Bio = record.Bio;
        player.Birthdate = record.Birthdate;
        player.HometownCity = record.HometownCity;
        player.HometownState = record.HometownState;
        player.HometownCountry = record.HometownCountry;
        player.LeagueJersey = record.Jersey;
        player.PrimaryPosition = record.PrimaryPosition;
        player.LeagueProfileUrl = record.ProfileUrl;
        player.Instagram = record.Instagram;
        player.Twitter = record.Twitter;
        player.TikTok = record.TikTok;
        player.YouTube = record.YouTube;
    }
}
