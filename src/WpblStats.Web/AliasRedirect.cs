using Microsoft.EntityFrameworkCore;
using WpblStats.Data;

namespace WpblStats.Web;

/// <summary>
/// Sends a request for a page under an alias id to the canonical page it is an alias of.
/// The feed mints a woman a new player id when she changes team and again for the
/// postseason (docs/api-recon.md caveat 53, issue #227), and gives every club a new team
/// id for the postseason (caveat 55, issue #235); each has one page, and every other id of
/// hers or its is a way of asking for it.
/// </summary>
public static class AliasRedirect
{
    /// <summary>
    /// Answers <c>301</c> with the canonical page for an alias id, and leaves every other
    /// request alone — a canonical id, and an id the site holds no player or team under,
    /// which the page itself answers with a 404.
    /// </summary>
    /// <remarks>
    /// Permanent, and middleware rather than something the page does, for
    /// <see cref="SupersededBoxscoreRedirect"/>'s reasons: until #227 and #235 every one of
    /// these ids was a page of its own in the sitemap, so they carry ranking signal that
    /// belongs to the one page, and the static SSR <c>NavigationManager</c> would answer
    /// with a 302. Placed beside that one in the pipeline, ahead of the component route and
    /// behind the output cache.
    /// <para>
    /// Read off <see cref="WpblStats.Core.Domain.Player.CanonicalProviderId"/> as it stands,
    /// so a player's target is whichever id <c>CanonicalPlayers</c> last chose: were her
    /// canonical page ever to move, the old one would start redirecting on the same
    /// recompute that moved it, with nothing here to change. A team's is
    /// <see cref="WpblStats.Core.Domain.Team.CanonicalProviderId"/>, which the alias table
    /// writes at ingest. A team is a row per season, so one id can be several rows that all
    /// name the same club: the first answers.
    /// </para>
    /// </remarks>
    public static void UseAliasRedirect(this WebApplication app) =>
        app.Use(async (context, next) =>
        {
            if (await CanonicalPathAsync(context) is { } canonical)
            {
                context.Response.Redirect(canonical, permanent: true);
                return;
            }

            await next(context);
        });

    private static async Task<string?> CanonicalPathAsync(HttpContext context)
    {
        if (SupersededBoxscoreRedirect.RouteId(context.Request.Path, "players") is { } playerId)
        {
            var db = context.RequestServices.GetRequiredService<WpblDbContext>();
            var canonical = await db.Players.AsNoTracking()
                .Where(player => player.ProviderId == playerId && player.CanonicalProviderId != playerId)
                .Select(player => player.CanonicalProviderId)
                .SingleOrDefaultAsync(context.RequestAborted);
            return canonical is null ? null : $"/players/{canonical}";
        }

        if (SupersededBoxscoreRedirect.RouteId(context.Request.Path, "teams") is { } teamId)
        {
            var db = context.RequestServices.GetRequiredService<WpblDbContext>();
            var canonical = await db.Teams.AsNoTracking()
                .Where(team => team.ProviderId == teamId && team.CanonicalProviderId != teamId)
                .Select(team => team.CanonicalProviderId)
                .FirstOrDefaultAsync(context.RequestAborted);
            return canonical is null ? null : $"/teams/{canonical}";
        }

        return null;
    }
}
