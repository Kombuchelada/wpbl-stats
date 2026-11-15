using System.Globalization;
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
    /// How many of <see cref="Players"/> carry no <c>stats_player_id</c> — drafted-but-unsigned
    /// and undrafted players, roughly half the directory, and a few signed women whose ids
    /// only an alias reaches. Surfaced so ingest can log the count.
    /// </summary>
    public required int WithoutStatsId { get; init; }

    /// <summary>
    /// Records dropped because nothing in them can be read: no ACF fields, ACF fields in the
    /// unformatted shape (docs/api-recon.md caveat 54), or neither a stats id nor a slug to
    /// find them by. Counted so a directory that changes shape under us says so in the log
    /// instead of quietly matching nobody.
    /// </summary>
    public required int Unreadable { get; init; }

    public static PlayerDirectoryPayload Parse(string json)
    {
        using var document = JsonDocument.Parse(json);

        var records = new List<LeaguePlayerRecord>();
        var unreadable = 0;
        foreach (var element in Acf.Records(document, "player directory"))
        {
            var record = ToRecord(element);
            if (record is null)
                unreadable++;
            else
                records.Add(record);
        }

        return new PlayerDirectoryPayload
        {
            Players = records,
            WithoutStatsId = records.Count(record => record.StatsPlayerId.Length == 0),
            Unreadable = unreadable,
        };
    }

    /// <summary>The record, or null when it cannot be read or carries no key to find it by.</summary>
    private static LeaguePlayerRecord? ToRecord(JsonElement element)
    {
        if (!element.TryGetProperty("acf", out var acf) || !Acf.IsFormatted(acf))
            return null;

        // Records without a stats id are kept, not dropped: the alias table reaches a signed
        // player whose record names none of her ids by its slug (caveat 53). Keeping them
        // cannot mint anyone — ingest only ever updates players a game already produced.
        var statsPlayerId = Acf.Field(acf, "stats_player_id");
        var slug = Acf.Text(element, "slug");
        if (statsPlayerId.Length == 0 && slug.Length == 0)
            return null;

        return new LeaguePlayerRecord
        {
            StatsPlayerId = statsPlayerId,
            Slug = slug,
            Name = Name(element, acf),
            PortraitUrl = Acf.ImageUrl(acf, "headshot"),
            Bio = Acf.Field(acf, "bio"),
            Birthdate = Birthdate(Acf.Field(acf, "birthdate")),
            HometownCity = Acf.Field(acf, "city"),
            HometownState = Acf.Field(acf, "state"),
            HometownCountry = Acf.Field(acf, "country"),
            Jersey = Acf.Field(acf, "jersey_number"),
            PrimaryPosition = Acf.Field(acf, "primary_position"),
            ProfileUrl = Acf.ProfileUrl(element),
            Instagram = Social(Acf.Field(acf, "instagram_account"), "instagram.com", handlePrefix: ""),
            Twitter = Social(Acf.Field(acf, "twitter_account"), "x.com", handlePrefix: ""),
            TikTok = Social(Acf.Field(acf, "tiktok_account"), "tiktok.com", handlePrefix: "@"),
            YouTube = Social(Acf.Field(acf, "youtube_account"), "youtube.com", handlePrefix: "@",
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
        var composed = $"{Acf.Field(acf, "first_name")} {Acf.Field(acf, "last_name")}".Trim();
        if (composed.Length > 0)
            return composed;

        return element.TryGetProperty("title", out var title)
            ? Acf.StripHtml(Acf.Text(title, "rendered"))
            : "";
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
    /// <summary>
    /// The Presto player id, and the directory's own join key — or empty, for a record the
    /// league never linked to one. Never match on name.
    /// </summary>
    public required string StatsPlayerId { get; init; }

    /// <summary>
    /// The record's WordPress slug — <c>paloma-benach</c> — which is how the alias table
    /// names a record that has no <see cref="StatsPlayerId"/> (docs/api-recon.md caveat 53).
    /// </summary>
    public required string Slug { get; init; }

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
