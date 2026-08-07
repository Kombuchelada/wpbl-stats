namespace WpblStats.Core.Domain;

/// <summary>
/// Where a game is played, as the league itself publishes it — the answer to the feed's
/// venue strings, which are blank on 29 of 33 games and disagree with each other on the
/// rest (api-recon caveat 5).
/// </summary>
/// <remarks>
/// The one entity on the site whose authority is the league's WordPress records rather
/// than the stats feed. It is a table with one row today, because the whole inaugural
/// season and postseason is at Robin Roberts Stadium; a second venue is an ordinary thing
/// for a league to acquire, and <see cref="Game.LeagueVenue"/> already points here.
/// </remarks>
public class Venue
{
    public int Id { get; set; }

    /// <summary>
    /// The WordPress post id — the upsert key, and how a league game record names its
    /// venue. Not a Presto id: the feed has no venue identity at all, only strings.
    /// </summary>
    public required string LeaguePostId { get; set; }

    public string Name { get; set; } = "";

    /// <summary>Street address as the league writes it, one line, verbatim.</summary>
    public string Address { get; set; } = "";

    public string City { get; set; } = "";
    public string State { get; set; } = "";

    /// <summary>Seats, when the league says. Null rather than zero when it doesn't.</summary>
    public int? Capacity { get; set; }

    public string MapUrl { get; set; } = "";

    /// <summary>The venue's page on the league's own site.</summary>
    public string LeagueProfileUrl { get; set; } = "";
}
