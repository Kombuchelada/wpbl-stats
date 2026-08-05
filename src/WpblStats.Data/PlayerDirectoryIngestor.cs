using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WpblStats.Core.League;

namespace WpblStats.Data;

/// <summary>
/// Applies a page of the league's WordPress player directory to the players the stats
/// feed already knows about, joined on <c>stats_player_id</c> → <c>Player.ProviderId</c>.
/// Idempotent, and it writes nothing but biography: a directory that goes away, changes
/// shape, or drops a player leaves every stat in the database untouched.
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
    /// <returns>How many known players the page updated, and how many records matched none.</returns>
    public async Task<(int Matched, int Unmatched)> IngestAsync(
        PlayerDirectoryPayload payload, CancellationToken cancellationToken = default)
    {
        var players = await db.Players.ToDictionaryAsync(p => p.ProviderId, cancellationToken);

        var matched = 0;
        foreach (var record in payload.Players)
        {
            if (!players.TryGetValue(record.StatsPlayerId, out var player))
                continue;

            matched++;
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

        var unmatched = payload.Players.Count - matched;
        if (unmatched > 0)
            logger?.LogInformation(
                "Player directory: {Unmatched} record(s) name a player no game has produced yet; skipped",
                unmatched);

        await DataVersions.BumpIfChangedAsync(db, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return (matched, unmatched);
    }
}
