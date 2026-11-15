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
        // Which URLs exist is not this file's question. SitePaths answers it once for both
        // readers — this and the nightly freshness snapshot (#119) — so a page type added
        // to the site cannot arrive in the sitemap and go missing from the record, or the
        // other way round. What is left here is the second half of the job: the date each
        // of those paths last changed (#177).
        var paths = await SitePaths.AllAsync(db, cancellationToken);

        // One read of the games, serving every URL's `lastmod`. Superseded entries are
        // excluded for the reason SitePaths leaves their pages out and one more: nothing
        // renders them, so they are not part of what any other page draws on either
        // (ADR-0006, issue #21).
        var games = await db.Games.AsNoTracking()
            .Where(g => g.SupersededByGameId == null)
            .Select(g => new GameChange(
                g.ProviderId,
                g.HomeTeam!.CanonicalProviderId,
                g.AwayTeam!.CanonicalProviderId,
                g.SourceUpdatedAt,
                g.BoxscoreUpdatedAt))
            .ToListAsync(cancellationToken);

        // What a page draws on is a decision this site has already made once, in
        // PageSubject (ADR-0007, issue #95): a game page follows its own game, a team page
        // its team's games, and a player page the whole league — because a league lead
        // moving bolds and unbolds a cell on her page, so a game she sat out can change
        // what it renders. A lastmod is that same reach read for a different purpose, the
        // newest of what a page draws on where freshness takes the least settled.
        // Keyed on the club's canonical id, which is the only team id SitePaths lists: a
        // club's page holds both halves of its year, its postseason id's games included
        // (issue #235).
        var league = Newest(games);
        var byTeam = games
            .SelectMany(game => new[]
            {
                (Team: game.HomeClubId, Game: game),
                (Team: game.AwayClubId, Game: game),
            })
            .GroupBy(pair => pair.Team, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => Newest(group.Select(pair => pair.Game)),
                StringComparer.Ordinal);
        var byGame = games.ToDictionary(
            game => game.ProviderId, game => Newest([game]), StringComparer.Ordinal);

        return new XElement(Ns + "urlset",
            paths.Select(path => Url(baseUri, path, LastModified(path, league, byTeam, byGame))));
    }

    /// <summary>
    /// The reach behind one path, as a date. The prefixes are the ones SitePaths builds, and
    /// anything that is neither a team nor a box score takes the league's newest — which is
    /// what the index, the players index and both leaderboards each draw on anyway, and is
    /// also the right default for a page type added to SitePaths and not to this method: too
    /// recent a lastmod costs a wasted fetch, too old costs a page that stops being recrawled.
    /// </summary>
    private static DateTimeOffset? LastModified(
        string path,
        DateTimeOffset? league,
        IReadOnlyDictionary<string, DateTimeOffset?> byTeam,
        IReadOnlyDictionary<string, DateTimeOffset?> byGame)
    {
        // /about is copy, changed by a deploy, so it is listed with no lastmod rather than
        // with an invented one. The one sentence on it the site itself moves — how many of
        // the league's game records joined to a game (#210) — does not change that: there is
        // no date on it to publish, since what it counts is the last reading of a collection
        // and not anything a game did, and dating the page by the league's schedule would
        // tell a crawler the copy had changed.
        if (path == "/about")
            return null;

        if (path.StartsWith("/teams/", StringComparison.Ordinal))
            return byTeam.GetValueOrDefault(path["/teams/".Length..]);

        if (path.StartsWith("/games/", StringComparison.Ordinal))
            return byGame.GetValueOrDefault(path["/games/".Length..]);

        return league;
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

    /// <param name="HomeClubId">The home club's canonical team id, whichever of its ids played.</param>
    /// <param name="AwayClubId">The away club's, likewise.</param>
    /// <param name="SourceUpdatedAt">The provider's clock on the schedule row.</param>
    /// <param name="BoxscoreUpdatedAt">The provider's clock on the newest boxscore snapshot.</param>
    private sealed record GameChange(
        string ProviderId,
        string HomeClubId,
        string AwayClubId,
        DateTimeOffset? SourceUpdatedAt,
        DateTimeOffset? BoxscoreUpdatedAt);
}
