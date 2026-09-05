using System.Globalization;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using WpblStats.Data;

namespace WpblStats.Web;

/// <summary>
/// Every player, team, box score and leaderboard URL — the SEO asset — with the date each
/// one last changed.
/// </summary>
public static class Sitemap
{
    private static readonly XNamespace Ns = "http://www.sitemaps.org/schemas/sitemap/0.9";

    /// <summary>
    /// The sitemap document for a site served at <paramref name="baseUri"/>. Absolute URLs
    /// use the request host, so the sitemap is correct wherever the site is served from.
    /// </summary>
    public static async Task<XElement> BuildAsync(
        string baseUri, WpblDbContext db, CancellationToken cancellationToken)
    {
        // One read of the games, serving both halves of the job: the game URLs, and every
        // other URL's `lastmod`. Superseded entries are excluded for two different reasons
        // that happen to agree — their box score pages have no content and every one of
        // them redirects to the game that was actually played, so listing them would spend
        // crawl budget to be told to go somewhere else (issue #21); and nothing renders
        // them, so they are not part of what any other page draws on either (ADR-0006).
        var games = await db.Games.AsNoTracking()
            .Where(g => g.SupersededByGameId == null)
            .Select(g => new GameChange(
                g.ProviderId,
                g.HomeTeam!.ProviderId,
                g.AwayTeam!.ProviderId,
                g.SourceUpdatedAt,
                g.BoxscoreUpdatedAt))
            .ToListAsync(cancellationToken);

        // What a page draws on is a decision this site has already made once, in
        // PageSubject (ADR-0007, issue #95): a game page follows its own game, a team page
        // its team's games, and a player page the whole league — because a league lead
        // moving bolds and unbolds a cell on her page, so a game she sat out can change
        // what it renders. A lastmod is that same reach read for a different purpose, the
        // newest of what a page draws on where freshness takes the least settled.
        var league = Newest(games);
        var byTeam = games
            .SelectMany(game => new[]
            {
                (Team: game.HomeTeamProviderId, Game: game),
                (Team: game.AwayTeamProviderId, Game: game),
            })
            .GroupBy(pair => pair.Team, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => Newest(group.Select(pair => pair.Game)),
                StringComparer.Ordinal);

        var urls = new List<XElement>
        {
            Url(baseUri, "/", league),
            // /about is copy, changed by a deploy, so it is listed with no lastmod rather
            // than with an invented one. The one sentence on it the site itself moves —
            // how many of the league's game records joined to a game (#210) — does not
            // change that: there is no date on it to publish, since what it counts is the
            // last reading of a collection and not anything a game did, and dating the
            // page by the league's schedule would tell a crawler the copy had changed.
            Url(baseUri, "/about", null),
            // The players index lists every player, so it moves whenever the league says
            // anything about any of them — the same reach as "/".
            Url(baseUri, "/players", league),
            Url(baseUri, "/leaders/batting", league),
            Url(baseUri, "/leaders/pitching", league),
        };

        // Distinct because a team and a player are one row per season they appear in, and
        // a URL names the subject rather than the row.
        foreach (var providerId in await db.Teams.AsNoTracking()
                     .Select(t => t.ProviderId).Distinct().ToListAsync(cancellationToken))
            urls.Add(Url(baseUri, "/teams/" + providerId, byTeam.GetValueOrDefault(providerId)));

        foreach (var providerId in await db.Players.AsNoTracking()
                     .Select(p => p.ProviderId).Distinct().ToListAsync(cancellationToken))
            urls.Add(Url(baseUri, "/players/" + providerId, league));

        foreach (var game in games)
            urls.Add(Url(baseUri, "/games/" + game.ProviderId, Newest([game])));

        return new XElement(Ns + "urlset", urls);
    }

    /// <summary>
    /// The newest moment the provider says any of <paramref name="games"/> changed, or null
    /// if it has said nothing about them yet — which is the state of a fixture the schedule
    /// has announced and no box score has been captured for.
    /// </summary>
    /// <remarks>
    /// Both clocks are the provider's, and this registry has established that neither is a
    /// change detector: the payload changes with <c>source_updated_at</c> frozen (caveats
    /// 24 and 30), and the clock moves for a scorer's decision this site does not render
    /// (caveat 25). That bounds what a <c>lastmod</c> here claims rather than ruling one
    /// out — it is a hint in the protocol's own terms, a frozen clock costs a delayed
    /// recrawl of one page and a moving one costs a single wasted fetch, and the case it
    /// buys is a settled season's several hundred URLs carrying a stable old date instead
    /// of no signal at all.
    /// </remarks>
    private static DateTimeOffset? Newest(IEnumerable<GameChange> games)
    {
        DateTimeOffset? newest = null;
        foreach (var game in games)
        foreach (var clock in new[] { game.SourceUpdatedAt, game.BoxscoreUpdatedAt })
            if (clock is { } moment && (newest is null || moment > newest))
                newest = moment;

        return newest;
    }

    /// <summary>
    /// One entry. <c>lastmod</c> is omitted rather than guessed where nothing is known, the
    /// protocol making it optional per URL; where it is known it is written as a W3C
    /// datetime in UTC, since the provider's clocks are instants and the offset they arrive
    /// in is not one of the things they are evidence of. Invariant culture because this is a
    /// wire format and the host's locale is not entitled to a say in it — a Finnish one
    /// would separate the time with dots, and a Thai one would date the file to 2569.
    /// </summary>
    private static XElement Url(string baseUri, string path, DateTimeOffset? lastModified) =>
        new(Ns + "url",
            new XElement(Ns + "loc", baseUri + path),
            lastModified is { } moment
                ? new XElement(Ns + "lastmod", moment.ToUniversalTime()
                        .ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture))
                : null);

    /// <param name="SourceUpdatedAt">The provider's clock on the schedule row.</param>
    /// <param name="BoxscoreUpdatedAt">The provider's clock on the newest boxscore snapshot.</param>
    private sealed record GameChange(
        string ProviderId,
        string HomeTeamProviderId,
        string AwayTeamProviderId,
        DateTimeOffset? SourceUpdatedAt,
        DateTimeOffset? BoxscoreUpdatedAt);
}
