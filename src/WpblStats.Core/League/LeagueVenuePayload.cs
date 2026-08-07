using System.Text.Json;

namespace WpblStats.Core.League;

/// <summary>
/// The league's venue records (<c>GET /wp-json/wp/v2/wpbl_venue</c>) — the answer to
/// api-recon caveat 5, where the feed's own venue strings are blank on 29 of 33 games and
/// no two of the filled ones agree.
/// </summary>
/// <remarks>
/// One record today, because the whole inaugural season and postseason is played at Robin
/// Roberts Stadium. It is modelled as a collection anyway: a second venue is a normal
/// thing for a league to acquire, and the games reference it by post id regardless.
/// </remarks>
public sealed class LeagueVenuePayload
{
    public required IReadOnlyList<LeagueVenueRecord> Venues { get; init; }

    public static LeagueVenuePayload Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return new LeagueVenuePayload
        {
            Venues = [.. Acf.Records(document, "venue").Select(ToRecord)],
        };
    }

    private static LeagueVenueRecord ToRecord(JsonElement record)
    {
        var acf = Acf.Fields(record);
        return new LeagueVenueRecord
        {
            PostId = Acf.Text(record, "id"),
            Name = Acf.Title(record),
            Address = Acf.Field(acf, "venue_address"),
            City = Acf.Field(acf, "venue_city"),
            State = Acf.Field(acf, "venue_state"),
            Capacity = Acf.Number(acf, "venue_capacity"),
            MapUrl = Acf.Url(acf, "venue_map_url"),
            ProfileUrl = Acf.ProfileUrl(record),
        };
    }
}

/// <summary>Where a game is played, as the league publishes it.</summary>
public sealed class LeagueVenueRecord
{
    /// <summary>The WordPress post id — how a game record references this venue.</summary>
    public required string PostId { get; init; }

    public required string Name { get; init; }
    public required string Address { get; init; }
    public required string City { get; init; }
    public required string State { get; init; }
    public required int? Capacity { get; init; }
    public required string MapUrl { get; init; }

    /// <summary>The venue's page on the league's own site.</summary>
    public required string ProfileUrl { get; init; }
}
