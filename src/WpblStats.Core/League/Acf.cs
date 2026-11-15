using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WpblStats.Core.League;

/// <summary>
/// Reading Advanced Custom Fields off a WordPress record, which is how every collection on
/// the league's site publishes its detail. Each field arrives as
/// <c>{value, value_formatted, simple_value_formatted, field}</c>, and <c>value</c> is the
/// clean scalar — <c>simple_value_formatted</c> is rendered HTML for several of them and
/// <c>field</c> is the form definition, not data (docs/api-recon.md § "Player bios and
/// portraits").
/// </summary>
/// <remarks>
/// Shared by the four payloads rather than copied into each: the shape is the provider's,
/// not any one collection's, and a provider that changes it changes it everywhere at once.
/// </remarks>
internal static partial class Acf
{
    /// <summary>The record's <c>acf</c> object, or a JSON null if it has none.</summary>
    public static JsonElement Fields(JsonElement record) =>
        record.TryGetProperty("acf", out var acf) && acf.ValueKind == JsonValueKind.Object
            ? acf
            : default;

    /// <summary>
    /// Whether a record's ACF fields arrived in the formatted shape every reader here
    /// expects — each one a <c>{value, …}</c> object. Since 2026-11-12 the league has served
    /// them as bare scalars instead (docs/api-recon.md caveat 54), which <see cref="Field"/>
    /// reads as empty, field by field, with no error: a record in that shape is not a record
    /// whose fields are all blank, and must not be applied as one.
    /// </summary>
    public static bool IsFormatted(JsonElement acf) =>
        acf.ValueKind == JsonValueKind.Object &&
        acf.EnumerateObject().Any() &&
        acf.EnumerateObject().All(field => field.Value.ValueKind == JsonValueKind.Object);

    /// <summary>An ACF field's clean scalar value, as text. Absent fields read as empty.</summary>
    public static string Field(JsonElement acf, string name) =>
        acf.ValueKind == JsonValueKind.Object && acf.TryGetProperty(name, out var field)
            ? Text(field, "value")
            : "";

    /// <summary>
    /// An ACF link field's URL. These arrive as an object — <c>{title, url, target}</c> —
    /// rather than a scalar, so <see cref="Field"/> reads them as empty.
    /// </summary>
    public static string LinkUrl(JsonElement acf, string name)
    {
        if (acf.ValueKind != JsonValueKind.Object ||
            !acf.TryGetProperty(name, out var field) ||
            !field.TryGetProperty("value", out var value) ||
            value.ValueKind != JsonValueKind.Object)
            return "";

        return HttpUrl(Text(value, "url"));
    }

    /// <summary>
    /// A plain text field holding a URL — the shape the ticket link and the map link take,
    /// where <see cref="LinkUrl"/>'s fields are ACF link objects. Same filter: anything
    /// that is not an http(s) URL is nothing, because a dead link on a page is worse than
    /// no link at all.
    /// </summary>
    public static string Url(JsonElement acf, string name) => HttpUrl(Field(acf, name));

    /// <summary>
    /// An ACF image field's URL. The field's own <c>value</c> is the WordPress attachment
    /// id ("6784"), and no endpoint turns that into a URL without a second request per
    /// record — so the only place the URL exists is the rendered <c>&lt;img&gt;</c> in
    /// <c>simple_value_formatted</c>, whose <c>src</c> is the medium (300px) rendition
    /// (docs/api-recon.md caveat 35). Its entities are decoded on the way out: the query
    /// params arrive separated by <c>&amp;amp;</c>.
    /// </summary>
    public static string ImageUrl(JsonElement acf, string name)
    {
        if (acf.ValueKind != JsonValueKind.Object || !acf.TryGetProperty(name, out var field))
            return "";

        var match = SrcAttribute().Match(Text(field, "simple_value_formatted"));
        return match.Success ? HttpUrl(WebUtility.HtmlDecode(match.Groups[1].Value)) : "";
    }

    /// <summary>
    /// A whole number, or null. Everything numeric arrives as a string (api-recon caveat
    /// 6), and a field nobody filled in arrives as an empty one.
    /// </summary>
    public static int? Number(JsonElement acf, string name) =>
        int.TryParse(Field(acf, name), out var number) ? number : null;

    /// <summary>
    /// The record's own page on the league's site — the credit link that hotlinked detail
    /// owes them, and the one field that is not an ACF field.
    /// </summary>
    public static string ProfileUrl(JsonElement record) => HttpUrl(Text(record, "link"));

    /// <summary>
    /// The term slugs a record carries in one taxonomy, read off WordPress's
    /// <c>class_list</c> — the body classes it would render the post with, where a term in
    /// taxonomy <c>t</c> appears as <c>t-slug</c>. So <c>game_type-regular-season</c> reads
    /// back as <c>regular-season</c>, and a record in no term of the taxonomy reads back
    /// as nothing.
    /// </summary>
    /// <remarks>
    /// The record also carries the taxonomy as an array of term ids — <c>"game_type": [47]</c>
    /// — and an id is the better key of the two, being immune to a slug being renamed. What
    /// it is not is a key we can resolve on its own: the id-to-slug map is the separate
    /// <c>game_type</c> collection (issue #208), captured under its own prefix, ingested by
    /// nothing, and read on its own cycle — so joining through it would mean a term table,
    /// an ingestor for it, and a games ingest that is wrong until that table is populated,
    /// all to learn a word this record already contains. Issue #211's notes sanction reading
    /// the class list for exactly that reason. The taxonomy stays the better source for
    /// anything the class list cannot answer, which is everything about a term but its slug.
    /// </remarks>
    public static IReadOnlyList<string> TermSlugs(JsonElement record, string taxonomy)
    {
        if (!record.TryGetProperty("class_list", out var classes) ||
            classes.ValueKind != JsonValueKind.Array)
            return [];

        var prefix = taxonomy + "-";
        return
        [
            .. classes.EnumerateArray()
                .Select(entry => entry.ValueKind == JsonValueKind.String ? entry.GetString() ?? "" : "")
                .Where(entry => entry.StartsWith(prefix, StringComparison.Ordinal))
                .Select(entry => entry[prefix.Length..]),
        ];
    }

    /// <summary>The post title, which WordPress publishes as rendered HTML.</summary>
    public static string Title(JsonElement record) =>
        record.TryGetProperty("title", out var title) ? StripHtml(Text(title, "rendered")) : "";

    public static string Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? "",
                JsonValueKind.Number => value.GetRawText(),
                _ => "",
            }
            : "";

    public static string StripHtml(string html) =>
        WebUtility.HtmlDecode(Tag().Replace(html, "")).Trim();

    /// <summary>
    /// The array of records, or a <see cref="FormatException"/> naming what arrived
    /// instead: WordPress serializes an error as an object, and a page that says so beats
    /// one that reads it as an empty collection and quietly publishes nothing.
    /// </summary>
    public static JsonElement.ArrayEnumerator Records(JsonDocument document, string collection)
    {
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new FormatException(
                $"The league's {collection} payload is not an array of records; WordPress " +
                $"serializes an error as an object ('{Truncate(document.RootElement.GetRawText())}').");

        return document.RootElement.EnumerateArray();
    }

    /// <summary>
    /// A URL we would put in an <c>href</c>, or nothing. These fields are hand-entered and
    /// a dead or non-http link on a page is worse than no link at all.
    /// </summary>
    private static string HttpUrl(string stored) =>
        Uri.TryCreate(stored.Trim(), UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? stored.Trim()
            : "";

    private static string Truncate(string json) => json.Length <= 120 ? json : json[..120] + "…";

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex("src=\"([^\"]+)\"")]
    private static partial Regex SrcAttribute();
}
