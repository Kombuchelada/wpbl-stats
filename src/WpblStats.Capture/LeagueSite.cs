using System.Globalization;

namespace WpblStats.Capture;

/// <summary>
/// The league's own marketing site, as capture sees it: pages of WordPress player records
/// over HTTP. Like <see cref="PrestoFeed"/> it hands back the bytes that arrived and never
/// a parsed object — nothing may interpret a response before it is archived.
/// </summary>
/// <remarks>
/// A different host from the stats proxy, with a different etiquette. Their
/// <c>robots.txt</c> allows generic agents and disallows every named AI crawler, and their
/// <c>Content-Signal</c> is <c>use=reference</c> — which is exactly what this is. So the
/// user-agent is sent explicitly, says who we are, and impersonates nobody
/// (docs/api-recon.md § "Player bios and portraits").
/// </remarks>
public sealed class LeagueSite(HttpClient http, CaptureOptions options) : IDisposable
{
    /// <summary>WordPress's own page count for the query, from <c>X-WP-TotalPages</c>.</summary>
    public const string TotalPagesHeader = "X-WP-TotalPages";

    /// <summary>Records per request — WordPress's own maximum for <c>per_page</c>, so the
    /// whole directory is two requests rather than seven.</summary>
    private const int PageSize = 100;

    /// <summary>One page of the player directory: the status, the body, and how many pages exist.</summary>
    public async Task<(int Status, byte[] Body, int TotalPages)> GetPlayerDirectoryPageAsync(
        int page, CancellationToken cancellationToken)
    {
        var url = $"{options.LeagueSiteUrl}/wp-json/wp/v2/wpbl_player?per_page={PageSize}&page={page}";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("User-Agent", options.UserAgent);

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
        return (
            (int)response.StatusCode,
            await response.Content.ReadAsByteArrayAsync(cancellationToken),
            TotalPages(response));
    }

    /// <summary>
    /// One page unless the header says otherwise: a missing or unreadable count means we
    /// take what we were given rather than guess at a second request.
    /// </summary>
    private static int TotalPages(HttpResponseMessage response) =>
        response.Headers.TryGetValues(TotalPagesHeader, out var values) &&
        int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var total) &&
        total > 0
            ? total
            : 1;

    public void Dispose() => http.Dispose();
}
