using System.Text.Json;

namespace WpblStats.Core.League;

/// <summary>
/// The league's team records (<c>GET /wp-json/wp/v2/wpbl_team</c>), which carry
/// <c>stats_team_id</c> — the same kind of published join key as the players'
/// <c>stats_player_id</c>, and the thing that makes a game record's date match exact
/// rather than approximate.
/// </summary>
/// <remarks>
/// The record's own name is the city alone ("New York"), where the feed says "New York
/// Heights", so this collection is not a naming authority the way the player directory is
/// (<c>Display.PlayerLabel</c>) — it is a join key, an abbreviation, and the league's own
/// colours.
/// </remarks>
public sealed class LeagueTeamPayload
{
    public required IReadOnlyList<LeagueTeamRecord> Teams { get; init; }

    public static LeagueTeamPayload Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return new LeagueTeamPayload
        {
            Teams = [.. Acf.Records(document, "team").Select(ToRecord)],
        };
    }

    private static LeagueTeamRecord ToRecord(JsonElement record)
    {
        var acf = Acf.Fields(record);
        return new LeagueTeamRecord
        {
            PostId = Acf.Text(record, "id"),
            StatsTeamId = Acf.Field(acf, "stats_team_id"),
            Abbreviation = Acf.Field(acf, "team_abbreviation"),
            PrimaryColor = Acf.Field(acf, "team_color_primary"),
            SecondaryColor = Acf.Field(acf, "team_color_secondary"),
            LogoUrl = Acf.ImageUrl(acf, "team_logo"),
            ProfileUrl = Acf.ProfileUrl(record),
        };
    }
}

/// <summary>One team as the league describes it.</summary>
public sealed class LeagueTeamRecord
{
    /// <summary>The WordPress post id — how a game record references this team.</summary>
    public required string PostId { get; init; }

    /// <summary>The Presto team id, and the only join key. Never match on name.</summary>
    public required string StatsTeamId { get; init; }

    public required string Abbreviation { get; init; }

    /// <summary>The league's own colours, as hex. Stored, and rendered nowhere yet —
    /// putting team colour on a stat page is a design decision, not an ingest one.</summary>
    public required string PrimaryColor { get; init; }

    public required string SecondaryColor { get; init; }

    /// <summary>
    /// The club's logo on the league's CDN, hotlinked rather than copied like the player
    /// portraits (issue #33, #74). Absent for a team that has not uploaded one, and it can
    /// be withdrawn at any time — so this is empty as often as it is filled, and every
    /// render of it needs a designed empty state.
    /// </summary>
    public required string LogoUrl { get; init; }

    /// <summary>The team's page on the league's own site.</summary>
    public required string ProfileUrl { get; init; }
}
