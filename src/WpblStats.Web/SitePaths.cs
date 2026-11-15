using Microsoft.EntityFrameworkCore;
using WpblStats.Data;

namespace WpblStats.Web;

/// <summary>
/// Every path this site holds a page for: the copy and league pages, and one per team,
/// player and box score.
/// </summary>
/// <remarks>
/// One list, two readers. <see cref="Sitemap"/> advertises it to crawlers (issue #97), each
/// path carrying the date its subject last changed (issue #177), and the nightly freshness
/// snapshot walks it (issue #119). A second enumeration would be right on the day it was
/// written and wrong on the day a page type was added to only one of them — and the
/// snapshot's failure is silent, since a page that is never asked about simply has no rows
/// rather than wrong ones.
///
/// This is the paths alone. What a page draws on — the reach that decides both its
/// <c>lastmod</c> and its freshness tier — is <c>PageSubject</c>'s to say (ADR-0007), so
/// nothing here needs to know that a player page follows the whole league.
/// </remarks>
public static class SitePaths
{
    /// <summary>
    /// The pages that exist whatever the database holds. Not derived from the router:
    /// <c>/quarantine</c> and <c>/styleguide</c> are routes too and belong in neither
    /// list — the first is a log of the moment rather than a reference page, the second
    /// carries <c>noindex</c>.
    /// </summary>
    private static readonly string[] Fixed =
        ["/", "/about", "/players", "/leaders/batting", "/leaders/pitching"];

    /// <summary>
    /// Every path, ordered so that two reads of an unchanged database produce the same
    /// sequence — the snapshot is stored as a file per day and diffed against yesterday's.
    /// </summary>
    public static async Task<IReadOnlyList<string>> AllAsync(
        WpblDbContext db, CancellationToken cancellationToken)
    {
        var paths = new List<string>(Fixed);

        // Distinct because a team and a player are a row per season, and one URL serves all
        // of them: without this a second season would advertise every team twice and hand
        // the snapshot two rows for one page. A club's canonical page only: its postseason
        // id redirects to it (issue #235), the player rule below, for a club. Named from
        // every row rather than the canonical id's own, because the page renders from
        // whichever of the club's rows the site holds, alias rows alone included.
        paths.AddRange(await db.Teams.AsNoTracking()
            .Select(t => "/teams/" + t.CanonicalProviderId).Distinct()
            .OrderBy(path => path).ToListAsync(cancellationToken));
        // A woman's canonical page only: every other id of hers redirects to it (issue
        // #227), so it is the superseded entries' case below, for a player.
        paths.AddRange(await db.Players.AsNoTracking()
            .Where(p => p.ProviderId == p.CanonicalProviderId)
            .Select(p => "/players/" + p.ProviderId).Distinct()
            .OrderBy(path => path).ToListAsync(cancellationToken));
        // Superseded entries are left out: their box score pages have no content, and every
        // one of them redirects to the game that was actually played, so listing them would
        // spend crawl budget to be told to go somewhere else (issue #21). The snapshot wants
        // them gone for the same reason from the other end — a tier for a page nobody can
        // read is a row that only dilutes what #120 measures.
        paths.AddRange(await db.Games.AsNoTracking()
            .Where(g => g.SupersededByGameId == null)
            .OrderBy(g => g.ProviderId)
            .Select(g => "/games/" + g.ProviderId).ToListAsync(cancellationToken));

        return paths;
    }
}
