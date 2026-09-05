using System.Globalization;
using System.Text.Json;

namespace WpblStats.Core.League;

/// <summary>
/// The league's own game records (<c>GET /wp-json/wp/v2/wpbl_game</c>) — where the league
/// states when a game starts, where it is played, and how to buy a ticket for it
/// (docs/api-recon.md § "The league's game records").
/// </summary>
/// <remarks>
/// What this collection is <em>not</em> is the bigger half of issue #76. The records
/// declare <c>attendance</c>, <c>game_duration</c>, <c>weather_conditions</c>,
/// <c>game_mvp</c>, <c>game_recap</c>, <c>notable_moments</c> and four pitcher-of-record
/// fields, and every one of them is empty on every record — including on games that went
/// final days before, whose other fields the league did come back and fill in. They are
/// declared-but-unfilled ACF fields, the same category as the player directory's
/// <c>height</c> and <c>scouting_report</c>. <see cref="LeagueGameRecord.UnpublishedFields"/>
/// carries the ones that are still empty, so the day the league starts filling them in is
/// a failing test rather than a discovery nobody makes.
/// </remarks>
public sealed class LeagueGamePayload
{
    /// <summary>
    /// The fields #76 was filed for. Read on every record so that "the league does not
    /// publish these" stays a measurement rather than a note in a document.
    /// </summary>
    private static readonly string[] AspirationalFields =
    [
        "attendance", "game_duration", "weather_conditions", "game_mvp", "player_of_game_note",
        "notable_moments", "game_recap", "away_starting_pitcher", "home_starting_pitcher",
        "winning_pitcher", "losing_pitcher", "save_pitcher",
    ];

    public required IReadOnlyList<LeagueGameRecord> Games { get; init; }

    public static LeagueGamePayload Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return new LeagueGamePayload
        {
            Games = [.. Acf.Records(document, "game").Select(ToRecord)],
        };
    }

    private static LeagueGameRecord ToRecord(JsonElement record)
    {
        var acf = Acf.Fields(record);
        var date = Date(Acf.Field(acf, "game_date"));

        return new LeagueGameRecord
        {
            StatsGameId = Acf.Field(acf, "stats_game_id"),
            GameTypes = Acf.TermSlugs(record, "game_type"),
            Date = date,
            Start = Start(date, Acf.Field(acf, "game_time"), Acf.Field(acf, "game_timezone")),
            Status = Acf.Field(acf, "game_status"),
            VenuePostId = Acf.Field(acf, "game_venue"),
            AwayTeamPostId = Acf.Field(acf, "away_team"),
            HomeTeamPostId = Acf.Field(acf, "home_team"),
            TicketStatus = Acf.Field(acf, "ticket_status"),
            TicketUrl = Acf.Url(acf, "ticket_url"),
            WatchEspnPlusUrl = Acf.LinkUrl(acf, "game_watch_espn_plus"),
            WatchYouTubeUrl = Acf.LinkUrl(acf, "game_watch_youtube_international"),
            ProfileUrl = Acf.ProfileUrl(record),
            UnpublishedFields =
                [.. AspirationalFields.Where(field => Acf.Field(acf, field).Length == 0)],
        };
    }

    /// <summary>
    /// The date, as <c>yyyyMMdd</c>. Unlike the players' birthdates (api-recon caveat 18)
    /// only the one format has been seen here, but both are accepted for the same reason:
    /// the collection is hand-maintained.
    /// </summary>
    private static DateOnly? Date(string stored) =>
        DateOnly.TryParseExact(stored, ["yyyyMMdd", "yyyy-MM-dd"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    /// <summary>
    /// When the game starts, as an instant. This is the field the collection exists for:
    /// the league states a wall clock and the zone it is meant in, which is exactly the
    /// pair the feed renders wrongly (api-recon caveat 22).
    /// <para>
    /// Every part has to be there and has to resolve. A record missing its time is the
    /// league's placeholder for a date it has not scheduled yet, and a zone that will not
    /// resolve is a host with no tz database — neither is a wall clock we can place, and a
    /// guess would be worse than falling back to the feed's own answer.
    /// </para>
    /// </summary>
    private static DateTimeOffset? Start(DateOnly? date, string time, string timeZone)
    {
        if (date is not { } day ||
            !TimeOnly.TryParseExact(time, "HH:mm:ss", out var clock) ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone))
            return null;

        var wallClock = day.ToDateTime(clock);
        return new DateTimeOffset(wallClock, zone.GetUtcOffset(wallClock)).ToUniversalTime();
    }
}

/// <summary>
/// One game as the league describes it. Every field is optional in practice: the records
/// are hand-maintained, the collection runs a month ahead of the season, and a game the
/// league has not scheduled yet is a date and nothing else.
/// </summary>
public sealed class LeagueGameRecord
{
    /// <summary>
    /// The Presto game id, when the league has filled it in — empty on every record until
    /// a game goes final, and filled on every one that has. It is the strong join; without
    /// it a record is matched on its date and its two teams.
    /// </summary>
    public required string StatsGameId { get; init; }

    /// <summary>
    /// The <c>game_type</c> terms the league filed this record under, as slugs —
    /// <c>regular-season</c>, <c>playoffs</c>, <c>championship</c>, <c>postseason</c>,
    /// <c>exhibition</c>. Usually one, sometimes two (the eleven postseason fixtures are
    /// filed under <c>postseason</c> as well as under the round), and on some records
    /// none at all: the eleven were posted in August tagged with nothing, and the league
    /// has been filling them in since. This is the second provider's answer to a question
    /// the first one has never answered — the Presto feed has emitted <c>game_type:
    /// "regular"</c> on every game it has ever served (ADR-0012).
    /// </summary>
    public required IReadOnlyList<string> GameTypes { get; init; }

    public required DateOnly? Date { get; init; }
    public required DateTimeOffset? Start { get; init; }

    /// <summary>The league's own status word — <c>scheduled</c> or <c>final</c>. Not the
    /// feed's status string, and not what the site renders.</summary>
    public required string Status { get; init; }

    /// <summary>WordPress post ids, which is how this collection references the others.</summary>
    public required string VenuePostId { get; init; }

    public required string AwayTeamPostId { get; init; }
    public required string HomeTeamPostId { get; init; }

    public required string TicketStatus { get; init; }
    public required string TicketUrl { get; init; }
    public required string WatchEspnPlusUrl { get; init; }
    public required string WatchYouTubeUrl { get; init; }

    /// <summary>The game's page on the league's own site.</summary>
    public required string ProfileUrl { get; init; }

    /// <summary>
    /// Which of the fields issue #76 was filed for are still empty on this record. All
    /// twelve, on every record captured so far.
    /// </summary>
    public required IReadOnlyList<string> UnpublishedFields { get; init; }
}
