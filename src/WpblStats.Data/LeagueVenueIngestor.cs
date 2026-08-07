using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;
using WpblStats.Core.League;

namespace WpblStats.Data;

/// <summary>
/// Upserts the league's venue records, keyed on the WordPress post id. The one place the
/// league's site mints rows rather than decorating the feed's: the feed has no venue
/// identity at all, only per-event strings that are mostly blank (api-recon caveat 5).
/// </summary>
public sealed class LeagueVenueIngestor(WpblDbContext db)
{
    /// <returns>How many venues the payload created or updated.</returns>
    public async Task<int> IngestAsync(
        LeagueVenuePayload payload, CancellationToken cancellationToken = default)
    {
        var venues = await db.Venues.ToDictionaryAsync(v => v.LeaguePostId, cancellationToken);

        var applied = 0;
        foreach (var record in payload.Venues)
        {
            // No post id is no upsert key, so there is nothing to be idempotent about.
            if (record.PostId.Length == 0)
                continue;

            applied++;

            if (!venues.TryGetValue(record.PostId, out var venue))
            {
                venue = new Venue { LeaguePostId = record.PostId };
                db.Venues.Add(venue);
                venues.Add(record.PostId, venue);
            }

            venue.Name = record.Name;
            venue.Address = record.Address;
            venue.City = record.City;
            venue.State = record.State;
            venue.Capacity = record.Capacity;
            venue.MapUrl = record.MapUrl;
            venue.LeagueProfileUrl = record.ProfileUrl;
        }

        await DataVersions.BumpIfChangedAsync(db, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return applied;
    }
}
