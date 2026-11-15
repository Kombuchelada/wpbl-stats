using Microsoft.EntityFrameworkCore;
using WpblStats.Data;

namespace WpblStats.Web;

/// <summary>
/// Sends a box score request for an entry the provider abandoned to the game that was
/// actually played (issue #16).
/// </summary>
public static class SupersededBoxscoreRedirect
{
    /// <summary>
    /// Answers <c>301</c> with the survivor's box score for a superseded entry, and leaves
    /// every other request alone.
    /// </summary>
    /// <remarks>
    /// Permanent rather than a 404, because these URLs have been in the sitemap since the
    /// season began and have accumulated ranking signal that belongs to the game a reader
    /// was looking for (issue #21); a 200 on an empty page is the bug this fixes. There is
    /// no explanatory page in between: unlike a line published from the league's own figures
    /// there is no number here to say anything about, so the disclosure is the provider-quirk
    /// registry and the reader just wants the box score.
    /// <para>
    /// Middleware rather than something the page does, because Blazor's static SSR answers
    /// <c>NavigationManager</c> with a 302 — the temporary one, which asks a crawler to keep
    /// both URLs. So this runs ahead of the component route, and behind the output cache, so
    /// a cache hit never pays for the lookup.
    /// </para>
    /// </remarks>
    public static void UseSupersededBoxscoreRedirect(this WebApplication app) =>
        app.Use(async (context, next) =>
        {
            if (RouteId(context.Request.Path, "games") is { } gameId)
            {
                var db = context.RequestServices.GetRequiredService<WpblDbContext>();
                var survivor = await db.Games.AsNoTracking()
                    .Where(game => game.ProviderId == gameId && game.SupersededByGameId != null)
                    .Select(game => game.SupersededBy!.ProviderId)
                    .SingleOrDefaultAsync(context.RequestAborted);

                if (survivor is not null)
                {
                    context.Response.Redirect($"/games/{survivor}", permanent: true);
                    return;
                }
            }

            await next(context);
        });

    /// <summary>
    /// The provider id a <c>/{route}/{id}</c> path names, or null if the path is not one.
    /// Matched on the shape the page components route — <c>/games/{id}</c>,
    /// <c>/players/{id}</c>, <c>/teams/{id}</c>, and nothing deeper — so a path this doesn't
    /// recognize simply carries on to the router. <see cref="AliasRedirect"/> reads player
    /// and team paths with it, for the same reasons.
    /// </summary>
    /// <remarks>
    /// The segment is matched case-insensitively because that is how the router matches it:
    /// were this stricter than the route, <c>/Games/&lt;abandoned id&gt;</c> would skip the
    /// redirect and be served the empty page this exists to stop serving. The id itself stays
    /// an exact comparison — it is the provider's opaque key, and two ids differing only in
    /// case are two different games as far as anything upstream is concerned.
    /// </remarks>
    internal static string? RouteId(PathString path, string route)
    {
        if (!path.HasValue)
            return null;

        var segments = path.Value.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments is [var segment, var id] &&
               segment.Equals(route, StringComparison.OrdinalIgnoreCase)
            ? id
            : null;
    }
}
