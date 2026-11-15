using Microsoft.EntityFrameworkCore;
using WpblStats.Data;

namespace WpblStats.Web;

/// <summary>
/// Sends a request for a woman's page under one of her alias ids to her canonical page
/// (issue #227). The feed mints her a new player id when she changes team and again for
/// the postseason (docs/api-recon.md caveat 53); she has one page, and every other id of
/// hers is a way of asking for it.
/// </summary>
public static class PlayerAliasRedirect
{
    /// <summary>
    /// Answers <c>301</c> with her canonical page for an alias id, and leaves every other
    /// request alone — her canonical id, and an id the site holds no player under, which
    /// the page itself answers with a 404.
    /// </summary>
    /// <remarks>
    /// Permanent, and middleware rather than something the page does, for
    /// <see cref="SupersededBoxscoreRedirect"/>'s reasons: until #227 every one of these ids
    /// was a page of its own in the sitemap, so they carry ranking signal that belongs to
    /// her one page, and the static SSR <c>NavigationManager</c> would answer with a 302.
    /// Placed beside that one in the pipeline, ahead of the component route and behind the
    /// output cache.
    /// <para>
    /// Read off <see cref="WpblStats.Core.Domain.Player.CanonicalProviderId"/> as it stands,
    /// so the target is whichever id <c>CanonicalPlayers</c> last chose: were her canonical
    /// page ever to move, the old one would start redirecting on the same recompute that
    /// moved it, with nothing here to change.
    /// </para>
    /// </remarks>
    public static void UsePlayerAliasRedirect(this WebApplication app) =>
        app.Use(async (context, next) =>
        {
            if (SupersededBoxscoreRedirect.RouteId(context.Request.Path, "players") is { } playerId)
            {
                var db = context.RequestServices.GetRequiredService<WpblDbContext>();
                var canonical = await db.Players.AsNoTracking()
                    .Where(player => player.ProviderId == playerId && player.CanonicalProviderId != playerId)
                    .Select(player => player.CanonicalProviderId)
                    .SingleOrDefaultAsync(context.RequestAborted);

                if (canonical is not null)
                {
                    context.Response.Redirect($"/players/{canonical}", permanent: true);
                    return;
                }
            }

            await next(context);
        });
}
