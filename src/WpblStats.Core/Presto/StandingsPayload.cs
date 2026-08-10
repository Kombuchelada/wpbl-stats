using System.Text.Json;
using System.Text.Json.Serialization;

namespace WpblStats.Core.Presto;

/// <summary>
/// A parsed snapshot of <c>GET /v1/seasons/&lt;sid&gt;/standings</c> — the league's own
/// ranked table, which is what this site shows rather than a table of its own
/// (docs/api-recon.md caveat 4).
/// </summary>
public sealed class StandingsPayload
{
    public required string SeasonId { get; init; }

    /// <summary>
    /// How far into the season the provider's calculation reaches. The staleness guard:
    /// a snapshot that knows less than the rows already stored never replaces them.
    /// </summary>
    public required DateTimeOffset? SourceThrough { get; init; }

    /// <summary>The teams in the order the provider ranked them, ties included.</summary>
    public required IReadOnlyList<StandingsTeam> Teams { get; init; }

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        // The feed serializes most numerics as strings; parse defensively.
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public static StandingsPayload Parse(string json)
    {
        var wire = JsonSerializer.Deserialize<WireStandings>(json, SerializerOptions)
            ?? throw new FormatException("Standings payload deserialized to null.");
        if (wire.SeasonId is not { Length: > 0 } seasonId)
            throw new FormatException("Standings payload is missing 'season_id'.");
        if (wire.Standings is null)
            throw new FormatException($"Standings payload for season '{seasonId}' has no 'standings' array.");

        return new StandingsPayload
        {
            SeasonId = seasonId,
            SourceThrough = wire.SourceThrough,
            Teams = wire.Standings.Select(ToTeam).ToList(),
        };
    }

    private static StandingsTeam ToTeam(WireTeam wire, int index)
    {
        if (wire.TeamId is not { Length: > 0 } teamId)
            throw new FormatException("Standings entry is missing 'team_id'.");

        return new StandingsTeam
        {
            // The provider's own array order, kept because it is the whole answer to
            // where two level teams go: `rank` repeats on a tie and `tiebreak_policy` is
            // "unresolved", so any secondary sort here would be this site inventing a
            // seeding again — the thing switching to this endpoint was meant to stop.
            Position = index,
            TeamId = teamId,
            TeamName = wire.TeamName ?? "",
            Rank = wire.Rank,
            Tied = wire.Tied,
            Wins = wire.Wins,
            Losses = wire.Losses,
            Ties = wire.Ties,
            WinningPercentage = wire.WinningPercentage,
            GamesBehind = wire.GamesBehind,
            RunDifferential = wire.RunDifferential,
        };
    }

    private sealed class WireStandings
    {
        [JsonPropertyName("season_id")] public string? SeasonId { get; set; }
        [JsonPropertyName("source_through")] public DateTimeOffset? SourceThrough { get; set; }
        [JsonPropertyName("standings")] public List<WireTeam>? Standings { get; set; }
    }

    // The columns the standings table shows, plus what orders it. The rest of the payload
    // — home/away splits, last ten, streak, runs for and against, hits, errors, team LOB,
    // and the season's `provisional`/`tie_policy`/`calculation_version` metadata — is
    // real and unmodelled: nothing renders it, and the Archive keeps every byte of it
    // (docs/api-recon.md caveat 4).
    private sealed class WireTeam
    {
        [JsonPropertyName("team_id")] public string? TeamId { get; set; }
        [JsonPropertyName("team_name")] public string? TeamName { get; set; }
        [JsonPropertyName("rank")] public int Rank { get; set; }
        [JsonPropertyName("tied")] public bool Tied { get; set; }
        [JsonPropertyName("wins")] public int Wins { get; set; }
        [JsonPropertyName("losses")] public int Losses { get; set; }
        [JsonPropertyName("ties")] public int Ties { get; set; }
        [JsonPropertyName("winning_percentage")] public double WinningPercentage { get; set; }
        [JsonPropertyName("games_behind")] public double GamesBehind { get; set; }
        [JsonPropertyName("run_differential")] public int RunDifferential { get; set; }
    }
}

/// <summary>One team's line in the league's published standings.</summary>
public sealed class StandingsTeam
{
    /// <summary>Where the provider listed it, zero-based — the order the table renders in.</summary>
    public required int Position { get; init; }

    public required string TeamId { get; init; }
    public required string TeamName { get; init; }
    public required int Rank { get; init; }

    /// <summary>Whether the provider says this rank is shared with another team.</summary>
    public required bool Tied { get; init; }

    public required int Wins { get; init; }
    public required int Losses { get; init; }
    public required int Ties { get; init; }
    public required double WinningPercentage { get; init; }
    public required double GamesBehind { get; init; }
    public required int RunDifferential { get; init; }
}
