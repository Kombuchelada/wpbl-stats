namespace WpblStats.Web.Freshness;

/// <summary>What a page draws on — the axis its freshness is computed along.</summary>
public enum PageSubjectKind
{
    /// <summary>Not a page this site declares a freshness for.</summary>
    None,

    /// <summary>One game's box score.</summary>
    Game,

    /// <summary>One player's season.</summary>
    Player,

    /// <summary>One team's season.</summary>
    Team,

    /// <summary>The league as a whole — the schedule, a leaderboard, /quarantine.</summary>
    League,

    /// <summary>Copy that only a deploy changes.</summary>
    Copy,
}

/// <summary>
/// The page a path names, and the thing behind it whose settledness decides its freshness.
/// </summary>
/// <remarks>
/// Recognising *which* page a path is has to happen somewhere, and the URL is the only
/// thing that says. What ADR-0007 rejected is a different move: inferring the *tier* from
/// the route shape, which gets player pages wrong. Here the shape only decides what to ask
/// the domain; <see cref="PageFreshness"/> answers with the domain's state in hand.
/// </remarks>
public readonly record struct PageSubject(PageSubjectKind Kind, string ProviderId = "")
{
    /// <summary>
    /// The subject of the page at <paramref name="path"/>, or
    /// <see cref="PageSubjectKind.None"/> for a path this does not recognise — a static
    /// asset, the sitemap, robots.txt, the health probe, the error and not-found pages.
    /// Anything unrecognised is left with no <c>Cache-Control</c> at all, so a page added
    /// later and not listed here is uncached rather than wrongly cached.
    /// </summary>
    /// <remarks>
    /// Route segments are compared case-insensitively because that is how the router
    /// matches them; a provider id stays an exact comparison, being an opaque upstream key
    /// (same reasoning as <see cref="SupersededBoxscoreRedirect"/>).
    /// </remarks>
    public static PageSubject Of(PathString path)
    {
        if (!path.HasValue)
            return default;

        var segments = path.Value.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments switch
        {
            // The schedule and standings the home page shows are the whole league's, and
            // so is a leaderboard. /quarantine is too: it lists every game publishing a
            // figure of the league's, so any game can add itself to it.
            [] => new PageSubject(PageSubjectKind.League),
            [var page] when Route(page, "quarantine") => new PageSubject(PageSubjectKind.League),
            // The player index lists every player row, so any game that puts a new name on
            // a boxscore roster changes it — the same "any game can add itself" the two
            // routes either side of this one have.
            [var page] when Route(page, "players") => new PageSubject(PageSubjectKind.League),
            [var section, var board] when Route(section, "leaders") &&
                (Route(board, "batting") || Route(board, "pitching")) =>
                new PageSubject(PageSubjectKind.League),

            [var page] when Route(page, "about") => new PageSubject(PageSubjectKind.Copy),

            [var section, var gameId] when Route(section, "games") =>
                new PageSubject(PageSubjectKind.Game, gameId),
            [var section, var playerId] when Route(section, "players") =>
                new PageSubject(PageSubjectKind.Player, playerId),
            [var section, var teamId] when Route(section, "teams") =>
                new PageSubject(PageSubjectKind.Team, teamId),

            _ => default,
        };

        static bool Route(string segment, string route) =>
            segment.Equals(route, StringComparison.OrdinalIgnoreCase);
    }
}
