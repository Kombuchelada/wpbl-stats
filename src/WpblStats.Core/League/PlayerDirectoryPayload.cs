using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WpblStats.Core.League;

/// <summary>
/// A parsed page of the league's WordPress player directory
/// (<c>GET /wp-json/wp/v2/wpbl_player</c>) — the only source of the biography the stats
/// feed never carried, joined to it on <c>stats_player_id</c>.
/// </summary>
/// <remarks>
/// This is a second provider on a second host, so it gets its own namespace rather than
/// sitting beside the Presto payloads: the two share no shape, no cadence, and no failure
/// mode. Each ACF field arrives as <c>{value, value_formatted, simple_value_formatted}</c>,
/// and <c>value</c> is the clean scalar — <c>simple_value_formatted</c> is rendered HTML
/// for several of them, so only the headshot (whose URL exists nowhere else) is read from
/// it (docs/api-recon.md § "Player bios and portraits").
/// </remarks>
public sealed partial class PlayerDirectoryPayload
{
    public required IReadOnlyList<LeaguePlayerRecord> Players { get; init; }

    /// <summary>
    /// Records dropped for carrying no <c>stats_player_id</c> — drafted-but-unsigned and
    /// undrafted players, roughly half the directory. Surfaced so ingest can log the skip
    /// rather than lose the count.
    /// </summary>
    public required int SkippedWithoutStatsId { get; init; }

    public static PlayerDirectoryPayload Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new FormatException(
                "Player directory payload is not an array of records; WordPress serializes an " +
                $"error as an object ('{Truncate(json)}').");

        var records = new List<LeaguePlayerRecord>();
        var skipped = 0;
        foreach (var element in document.RootElement.EnumerateArray())
        {
            var record = ToRecord(element);
            if (record is null)
                skipped++;
            else
                records.Add(record);
        }

        return new PlayerDirectoryPayload { Players = records, SkippedWithoutStatsId = skipped };
    }

    /// <summary>The record, or null when it carries no join key.</summary>
    private static LeaguePlayerRecord? ToRecord(JsonElement element)
    {
        if (!element.TryGetProperty("acf", out var acf) || acf.ValueKind != JsonValueKind.Object)
            return null;

        var statsPlayerId = Field(acf, "stats_player_id");
        if (statsPlayerId.Length == 0)
            return null;

        return new LeaguePlayerRecord
        {
            StatsPlayerId = statsPlayerId,
            Name = Name(element, acf),
            PortraitUrl = PortraitUrl(acf),
            Bio = Field(acf, "bio"),
            Birthdate = Birthdate(Field(acf, "birthdate")),
            HometownCity = Field(acf, "city"),
            HometownState = Field(acf, "state"),
            HometownCountry = Field(acf, "country"),
            Jersey = Field(acf, "jersey_number"),
            PrimaryPosition = Field(acf, "primary_position"),
            ProfileUrl = Text(element, "link"),
            Instagram = Social(Field(acf, "instagram_account"), "instagram.com", handlePrefix: ""),
            Twitter = Social(Field(acf, "twitter_account"), "x.com", handlePrefix: ""),
            TikTok = Social(Field(acf, "tiktok_account"), "tiktok.com", handlePrefix: "@"),
            YouTube = Social(Field(acf, "youtube_account"), "youtube.com", handlePrefix: "@",
                requireAtHandle: true),
        };
    }

    /// <summary>
    /// The name the league itself publishes, which is the naming authority the feed's
    /// mangled strings do not provide (docs/api-recon.md caveats 7 and 17). The post title
    /// is the fallback: it is rendered HTML, and it is what shows on their own page.
    /// </summary>
    private static string Name(JsonElement element, JsonElement acf)
    {
        var composed = $"{Field(acf, "first_name")} {Field(acf, "last_name")}".Trim();
        if (composed.Length > 0)
            return composed;

        return element.TryGetProperty("title", out var title)
            ? StripHtml(Text(title, "rendered"))
            : "";
    }

    /// <summary>
    /// The portrait, which the API publishes only as a rendered <c>&lt;img&gt;</c> — the
    /// field's own <c>value</c> is the attachment id, and no endpoint turns that into a URL
    /// without a second request per player. The <c>src</c> is the medium (300px) rendition.
    /// </summary>
    private static string PortraitUrl(JsonElement acf)
    {
        if (!acf.TryGetProperty("headshot", out var headshot))
            return "";

        var match = SrcAttribute().Match(Text(headshot, "simple_value_formatted"));
        return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value) : "";
    }

    /// <summary>
    /// Both formats the field is stored in (docs/api-recon.md caveat 18). An unparseable
    /// birthdate is no birthdate: an age is worth having only if it is right.
    /// </summary>
    private static DateOnly? Birthdate(string stored) =>
        DateOnly.TryParseExact(stored, ["yyyyMMdd", "yyyy-MM-dd"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    /// <summary>
    /// One canonical profile URL per platform, or nothing. The fields are free text and
    /// hold plenty that is not a handle — a display name with spaces, a lone dash, a link
    /// to a video (caveat 19) — and a dead link on a player page is worse than no link, so
    /// anything that does not reduce to a plausible handle is dropped.
    /// </summary>
    /// <param name="requireAtHandle">
    /// YouTube only, where a URL may be a channel, a video, or a search: only the
    /// <c>@handle</c> form names a person, so nothing else is accepted.
    /// </param>
    private static string Social(string stored, string host, string handlePrefix, bool requireAtHandle = false)
    {
        var handle = stored.Trim();
        if (handle.Length == 0)
            return "";

        if (Uri.TryCreate(handle, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
                return "";
            handle = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        }
        else if (requireAtHandle)
        {
            return ""; // A bare word is as likely a channel name as a handle; we can't tell.
        }

        if (requireAtHandle && !handle.StartsWith('@'))
            return "";

        handle = handle.TrimStart('@');
        return Handle().IsMatch(handle) ? $"https://{host}/{handlePrefix}{handle}" : "";
    }

    /// <summary>An ACF field's clean scalar value, as text. Absent fields read as empty.</summary>
    private static string Field(JsonElement acf, string name) =>
        acf.TryGetProperty(name, out var field) ? Text(field, "value") : "";

    private static string Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? "",
                JsonValueKind.Number => value.GetRawText(),
                _ => "",
            }
            : "";

    private static string StripHtml(string html) =>
        WebUtility.HtmlDecode(Tag().Replace(html, "")).Trim();

    private static string Truncate(string json) =>
        json.Length <= 120 ? json : json[..120] + "…";

    [GeneratedRegex("src=\"([^\"]+)\"")]
    private static partial Regex SrcAttribute();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();

    /// <summary>What every one of these platforms allows in a handle, and nothing else.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9._-]{2,30}$")]
    private static partial Regex Handle();
}

/// <summary>
/// One player as the league describes her. Every field is optional in practice — half the
/// roster has no bio, a third no hometown state — so absent reads as empty rather than as
/// a failure, and the page must look right without any of it.
/// </summary>
public sealed class LeaguePlayerRecord
{
    /// <summary>The Presto player id, and the only join key. Never match on name.</summary>
    public required string StatsPlayerId { get; init; }

    public required string Name { get; init; }
    public required string PortraitUrl { get; init; }
    public required string Bio { get; init; }
    public required DateOnly? Birthdate { get; init; }
    public required string HometownCity { get; init; }
    public required string HometownState { get; init; }
    public required string HometownCountry { get; init; }
    public required string Jersey { get; init; }
    public required string PrimaryPosition { get; init; }

    /// <summary>Her page on the league's own site — the credit link a hotlinked portrait owes.</summary>
    public required string ProfileUrl { get; init; }

    public required string Instagram { get; init; }
    public required string Twitter { get; init; }
    public required string TikTok { get; init; }
    public required string YouTube { get; init; }
}
