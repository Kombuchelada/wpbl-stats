using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WpblStats.Core.Presto;

/// <summary>
/// A parsed snapshot of <c>GET /v1/games/{id}/boxscore</c> — linescore, totals, and
/// per-player batting/pitching lines for both teams. Presto omits zero-valued stat keys,
/// so every stat reads as 0 when absent; full derived completeness comes later from
/// play-by-play (the raw payload keeps the plays we don't parse here).
/// </summary>
public sealed class BoxscorePayload
{
    public required string GameId { get; init; }
    public required string GameStatus { get; init; }
    public required DateTimeOffset? SourceUpdatedAt { get; init; }

    /// <summary>Null iff <see cref="IsEmptyShell"/> — the shell carries no team data worth keeping.</summary>
    public required BoxscoreTeam? AwayTeam { get; init; }
    public required BoxscoreTeam? HomeTeam { get; init; }

    /// <summary>
    /// The provider serves pre-game "empty shell" boxscores for unplayed (and ghost)
    /// games: blank team ids and codes, null line/players/starters. A shell carries
    /// nothing to ingest — it is not an error, and not proof the game hasn't started
    /// (see docs/api-recon.md, "Ghost schedule entries").
    /// </summary>
    [MemberNotNullWhen(false, nameof(AwayTeam), nameof(HomeTeam))]
    public bool IsEmptyShell => AwayTeam is null;

    public static BoxscorePayload Parse(string json)
    {
        var envelope = JsonSerializer.Deserialize<WireEnvelope>(json)
            ?? throw new FormatException("Boxscore payload deserialized to null.");
        var wire = envelope.Boxscore
            ?? throw new FormatException("Boxscore payload has no 'boxscore' object.");
        if (string.IsNullOrEmpty(wire.GameId))
            throw new FormatException("Boxscore payload is missing 'game_id'.");

        var isShell = wire.Teams is null || wire.Teams.All(t =>
            string.IsNullOrEmpty(t.Id) && t.Players is null or [] && t.Line is null or []);

        return new BoxscorePayload
        {
            GameId = wire.GameId,
            GameStatus = wire.GameStatus ?? "",
            SourceUpdatedAt = wire.SourceUpdatedAt,
            AwayTeam = isShell ? null : ToTeam(wire, "away"),
            HomeTeam = isShell ? null : ToTeam(wire, "home"),
        };
    }

    private static BoxscoreTeam ToTeam(WireBoxscore wire, string side)
    {
        var team = wire.Teams?.SingleOrDefault(t => t.Side == side)
            ?? throw new FormatException($"Boxscore payload has no '{side}' team (game_id: '{wire.GameId}').");
        if (string.IsNullOrEmpty(team.Id))
            throw new FormatException($"Boxscore '{side}' team is missing 'id' (game_id: '{wire.GameId}').");

        return new BoxscoreTeam
        {
            TeamId = team.Id,
            Name = team.Name ?? "",
            InningRuns = (team.Line ?? []).OrderBy(i => i.Inning).Select(i => i.Runs).ToList(),
            Runs = team.Totals?.Runs ?? 0,
            Hits = team.Totals?.Hits ?? 0,
            Errors = team.Totals?.Errors ?? 0,
            // Bench players who never appeared come through with an empty id and no stat
            // sections; without a provider id there is nothing to upsert, so drop them.
            Players = (team.Players ?? [])
                .Where(p => !string.IsNullOrEmpty(p.Id) || p.Hitting is not null || p.Pitching is not null)
                .Select(ToPlayer)
                .ToList(),
        };
    }

    private static BoxscorePlayer ToPlayer(WirePlayer wire, int entryOrder)
    {
        if (string.IsNullOrEmpty(wire.Id))
            throw new FormatException($"Boxscore player '{wire.Name}' is missing 'id'.");

        return new BoxscorePlayer
        {
            PlayerId = wire.Id,
            Name = wire.Name ?? "",
            Position = wire.Position ?? "",
            LineupSpot = Int(wire.Spot),
            EntryOrder = entryOrder,
            Batting = wire.Hitting is null ? null : new BoxscoreBattingLine
            {
                AtBats = Int(wire.Hitting, "ab"),
                Runs = Int(wire.Hitting, "r"),
                Hits = Int(wire.Hitting, "h"),
                RunsBattedIn = Int(wire.Hitting, "rbi"),
                Walks = Int(wire.Hitting, "bb"),
                Strikeouts = Int(wire.Hitting, "so"),
            },
            Pitching = wire.Pitching is null ? null : new BoxscorePitchingLine
            {
                AppearanceOrder = Int(wire.Pitching, "appear"),
                InningsPitched = Str(wire.Pitching, "ip"),
                Hits = Int(wire.Pitching, "h"),
                Runs = Int(wire.Pitching, "r"),
                EarnedRuns = Int(wire.Pitching, "er"),
                Walks = Int(wire.Pitching, "bb"),
                Strikeouts = Int(wire.Pitching, "so"),
            },
        };
    }

    // Stat values arrive as strings ("5", "7.0", ".600"); omitted keys mean zero.
    private static int Int(Dictionary<string, string?> stats, string key) =>
        stats.TryGetValue(key, out var value) ? Int(value) : 0;

    private static int Int(string? value) =>
        int.TryParse(value, out var parsed) ? parsed : 0;

    private static string Str(Dictionary<string, string?> stats, string key) =>
        stats.TryGetValue(key, out var value) ? value ?? "" : "";

    private sealed class WireEnvelope
    {
        [JsonPropertyName("boxscore")] public WireBoxscore? Boxscore { get; set; }
    }

    private sealed class WireBoxscore
    {
        [JsonPropertyName("game_id")] public string? GameId { get; set; }
        [JsonPropertyName("game_status")] public string? GameStatus { get; set; }
        [JsonPropertyName("source_updated_at")] public DateTimeOffset? SourceUpdatedAt { get; set; }
        [JsonPropertyName("teams")] public List<WireTeam>? Teams { get; set; }
    }

    private sealed class WireTeam
    {
        [JsonPropertyName("side")] public string? Side { get; set; }
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("line")] public List<WireInning>? Line { get; set; }
        [JsonPropertyName("totals")] public WireTotals? Totals { get; set; }
        [JsonPropertyName("players")] public List<WirePlayer>? Players { get; set; }
    }

    private sealed class WireInning
    {
        [JsonPropertyName("inning")] public int Inning { get; set; }
        [JsonPropertyName("runs")] public int Runs { get; set; }
    }

    private sealed class WireTotals
    {
        [JsonPropertyName("runs")] public int Runs { get; set; }
        [JsonPropertyName("hits")] public int Hits { get; set; }
        [JsonPropertyName("errors")] public int Errors { get; set; }
    }

    private sealed class WirePlayer
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("position")] public string? Position { get; set; }
        [JsonPropertyName("spot")] public string? Spot { get; set; }
        [JsonPropertyName("hitting")] public Dictionary<string, string?>? Hitting { get; set; }
        [JsonPropertyName("pitching")] public Dictionary<string, string?>? Pitching { get; set; }
    }
}

/// <summary>One team's half of a boxscore: linescore, totals, and player lines.</summary>
public sealed class BoxscoreTeam
{
    public required string TeamId { get; init; }
    public required string Name { get; init; }

    /// <summary>Runs per inning in inning order; shorter than the game while it's in progress.</summary>
    public required IReadOnlyList<int> InningRuns { get; init; }

    public required int Runs { get; init; }
    public required int Hits { get; init; }
    public required int Errors { get; init; }
    public required IReadOnlyList<BoxscorePlayer> Players { get; init; }
}

/// <summary>One player's boxscore entry. Bench players carry neither a batting nor a pitching line.</summary>
public sealed class BoxscorePlayer
{
    public required string PlayerId { get; init; }
    public required string Name { get; init; }
    public required string Position { get; init; }
    public required int LineupSpot { get; init; }

    /// <summary>Index within the team's player list — orders substitutes after starters at the same spot.</summary>
    public required int EntryOrder { get; init; }

    public required BoxscoreBattingLine? Batting { get; init; }
    public required BoxscorePitchingLine? Pitching { get; init; }
}

public sealed class BoxscoreBattingLine
{
    public required int AtBats { get; init; }
    public required int Runs { get; init; }
    public required int Hits { get; init; }
    public required int RunsBattedIn { get; init; }
    public required int Walks { get; init; }
    public required int Strikeouts { get; init; }
}

public sealed class BoxscorePitchingLine
{
    /// <summary>The provider's 1-based pitching-change order within the game.</summary>
    public required int AppearanceOrder { get; init; }

    /// <summary>Verbatim provider innings-pitched string, e.g. "2.2" (baseball thirds notation).</summary>
    public required string InningsPitched { get; init; }

    public required int Hits { get; init; }
    public required int Runs { get; init; }
    public required int EarnedRuns { get; init; }
    public required int Walks { get; init; }
    public required int Strikeouts { get; init; }
}
