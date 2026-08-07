using System.Text.Json;
using System.Text.Json.Serialization;

namespace WpblStats.Core.Presto;

/// <summary>
/// A parsed snapshot of <c>GET /v1/games</c> — the full season schedule with per-game state.
/// </summary>
public sealed class GamesIndexPayload
{
    public required IReadOnlyList<GamesIndexGame> Games { get; init; }

    /// <summary>
    /// Entries dropped for lacking team ids — the blank-record ghost (caveat 3).
    /// Surfaced so ingestion can log the skip instead of losing entries silently.
    /// </summary>
    public required int SkippedGhostEntries { get; init; }

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        // The feed serializes most numerics as strings; parse defensively.
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public static GamesIndexPayload Parse(string json)
    {
        var wire = JsonSerializer.Deserialize<WireIndex>(json, SerializerOptions)
            ?? throw new FormatException("Games index payload deserialized to null.");
        if (wire.Games is null)
            throw new FormatException("Games index payload has no 'games' array.");

        var usable = wire.Games.Where(HasTeamIds).ToList();
        return new GamesIndexPayload
        {
            Games = usable.Select(ToGame).ToList(),
            SkippedGhostEntries = wire.Games.Count - usable.Count,
        };
    }

    // The blank-record ghost (docs/api-recon.md caveat 3) can arrive with no team ids
    // at all. An id-less entry can't key a team upsert, so skip it rather than halt
    // the snapshot; a previously ingested version of the game keeps its last state.
    private static bool HasTeamIds(WireGame wire) =>
        !string.IsNullOrEmpty(wire.HomeTeamId) && !string.IsNullOrEmpty(wire.AwayTeamId);

    private static GamesIndexGame ToGame(WireGame wire)
    {
        return new GamesIndexGame
        {
            GameId = Require(wire.GameId, "game_id"),
            SeasonId = Require(wire.SeasonId, "season_id"),
            SeasonName = wire.PrestoData?.Teams?.HomeTeam?.Season?.SeasonName ?? "",
            HomeTeamId = Require(wire.HomeTeamId, "home_team_id"),
            HomeTeamName = wire.HomeTeamName ?? "",
            AwayTeamId = Require(wire.AwayTeamId, "away_team_id"),
            AwayTeamName = wire.AwayTeamName ?? "",
            GameType = wire.GameType ?? "",
            CountsInStandings = wire.CountsInStandings,
            Status = wire.Status ?? "",
            ScheduledStart = wire.ScheduledStart,
            CompletedAt = wire.CompletedAt,
            UpdatedAt = wire.UpdatedAt,
            HomeScore = wire.State?.HomeScore ?? 0,
            AwayScore = wire.State?.AwayScore ?? 0,
            // Venue context is hand-typed per event and mostly blank (api-recon caveat 5);
            // lifted verbatim, from presto_data because that is where the address fields live.
            Venue = wire.PrestoData?.Venue ?? "",
            VenueAddress = wire.PrestoData?.Address ?? "",
            VenueCity = wire.PrestoData?.City ?? "",
            VenueState = wire.PrestoData?.StateCountry ?? "",
            VenueZip = wire.PrestoData?.ZipCode ?? "",
            TimeZone = wire.PrestoData?.TimeZone ?? "",
            // The feed's only structured weather fact, and the only durable one: the
            // status prose drops "- Weather Delay" days later, this flag does not
            // (api-recon caveat 16).
            IsWeatherDelay = wire.PrestoData?.EventType?.IsWeatherDelay ?? false,
            IsPostSeason = wire.PrestoData?.EventType?.IsPostSeason ?? false,
            IsSuspended = wire.PrestoData?.EventType?.IsSuspended ?? false,
            IsNoContest = wire.PrestoData?.EventType?.NoContest ?? false,
            Notes = wire.PrestoData?.Notes ?? "",
        };

        string Require(string? value, string field) =>
            string.IsNullOrEmpty(value)
                ? throw new FormatException($"Games index entry is missing '{field}' (game_id: '{wire.GameId}').")
                : value;
    }

    private sealed class WireIndex
    {
        [JsonPropertyName("games")] public List<WireGame>? Games { get; set; }
    }

    private sealed class WireGame
    {
        [JsonPropertyName("game_id")] public string? GameId { get; set; }
        [JsonPropertyName("season_id")] public string? SeasonId { get; set; }
        [JsonPropertyName("home_team_id")] public string? HomeTeamId { get; set; }
        [JsonPropertyName("home_team_name")] public string? HomeTeamName { get; set; }
        [JsonPropertyName("away_team_id")] public string? AwayTeamId { get; set; }
        [JsonPropertyName("away_team_name")] public string? AwayTeamName { get; set; }
        [JsonPropertyName("game_type")] public string? GameType { get; set; }
        [JsonPropertyName("counts_in_standings")] public bool CountsInStandings { get; set; }
        [JsonPropertyName("status")] public string? Status { get; set; }
        [JsonPropertyName("scheduled_start")] public DateTimeOffset? ScheduledStart { get; set; }
        [JsonPropertyName("completed_at")] public DateTimeOffset? CompletedAt { get; set; }
        [JsonPropertyName("updated_at")] public DateTimeOffset? UpdatedAt { get; set; }
        [JsonPropertyName("state")] public WireState? State { get; set; }
        [JsonPropertyName("presto_data")] public WirePrestoData? PrestoData { get; set; }
    }

    private sealed class WireState
    {
        [JsonPropertyName("home_score")] public int? HomeScore { get; set; }
        [JsonPropertyName("away_score")] public int? AwayScore { get; set; }
    }

    // Only the sliver of presto_data we consume; the raw payload stays in the archive.
    private sealed class WirePrestoData
    {
        [JsonPropertyName("teams")] public WirePrestoTeams? Teams { get; set; }
        [JsonPropertyName("eventType")] public WirePrestoEventType? EventType { get; set; }
        [JsonPropertyName("notes")] public string? Notes { get; set; }
        [JsonPropertyName("venue")] public string? Venue { get; set; }
        [JsonPropertyName("address")] public string? Address { get; set; }
        [JsonPropertyName("city")] public string? City { get; set; }
        [JsonPropertyName("stateCountry")] public string? StateCountry { get; set; }
        [JsonPropertyName("zipCode")] public string? ZipCode { get; set; }
        [JsonPropertyName("timeZone")] public string? TimeZone { get; set; }
    }

    private sealed class WirePrestoTeams
    {
        [JsonPropertyName("homeTeam")] public WirePrestoTeam? HomeTeam { get; set; }
    }

    // The four eventType flags that carry information. The others are constants across
    // every archived snapshot — isOverall and statsCount are true for all 33 games,
    // isConference/isDivision/isNational/isRegional/isNeutral false for all — so they
    // say nothing about a game and are left in the Archive (api-recon caveat 5).
    private sealed class WirePrestoEventType
    {
        [JsonPropertyName("isWeatherDelay")] public bool IsWeatherDelay { get; set; }
        [JsonPropertyName("isPostSeason")] public bool IsPostSeason { get; set; }
        [JsonPropertyName("isSuspended")] public bool IsSuspended { get; set; }
        [JsonPropertyName("noContest")] public bool NoContest { get; set; }
    }

    private sealed class WirePrestoTeam
    {
        [JsonPropertyName("season")] public WirePrestoSeason? Season { get; set; }
    }

    private sealed class WirePrestoSeason
    {
        [JsonPropertyName("seasonName")] public string? SeasonName { get; set; }
    }
}

/// <summary>One game entry from the games index, flattened to the fields the schema stores.</summary>
public sealed class GamesIndexGame
{
    public required string GameId { get; init; }
    public required string SeasonId { get; init; }
    public required string SeasonName { get; init; }
    public required string HomeTeamId { get; init; }
    public required string HomeTeamName { get; init; }
    public required string AwayTeamId { get; init; }
    public required string AwayTeamName { get; init; }
    public required string GameType { get; init; }
    public required bool CountsInStandings { get; init; }
    public required string Status { get; init; }
    public required DateTimeOffset? ScheduledStart { get; init; }
    public required DateTimeOffset? CompletedAt { get; init; }
    public required DateTimeOffset? UpdatedAt { get; init; }
    public required int HomeScore { get; init; }
    public required int AwayScore { get; init; }

    /// <summary>Venue context, verbatim; empty on the many entries nobody filled in.</summary>
    public required string Venue { get; init; }
    public required string VenueAddress { get; init; }
    public required string VenueCity { get; init; }
    public required string VenueState { get; init; }
    public required string VenueZip { get; init; }

    /// <summary>IANA time zone — the provider's America/New_York default on unfilled entries.</summary>
    public required string TimeZone { get; init; }

    /// <summary>
    /// Event flags, from <c>presto_data.eventType</c>. <see cref="IsWeatherDelay"/> is
    /// the feed's one structured weather fact and outlives the status prose that carried
    /// it; the other three are all false so far but describe things that do happen.
    /// </summary>
    public required bool IsWeatherDelay { get; init; }
    public required bool IsPostSeason { get; init; }
    public required bool IsSuspended { get; init; }
    public required bool IsNoContest { get; init; }

    /// <summary>Free-text event note. Empty on every entry archived so far.</summary>
    public required string Notes { get; init; }
}
