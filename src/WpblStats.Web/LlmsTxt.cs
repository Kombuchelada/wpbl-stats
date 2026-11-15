namespace WpblStats.Web;

/// <summary>
/// The site described to an answer engine in one file, per the llmstxt.org convention
/// (issue #185, from #21).
/// </summary>
/// <remarks>
/// <c>robots.txt</c> says answer engines may read and cite this site (<c>ai-input=yes</c>,
/// issue #97) and <c>sitemap.xml</c> hands them every URL. Neither says what the site is,
/// and neither says what a figure taken off one of these pages actually is — which is the
/// thing this project is most careful about everywhere else. <c>/about</c> names the gap:
/// a number lifted out of its page leaves the per-page notice behind, and nothing travels
/// with it. An answer engine is the one consumer that gap can be closed for directly, so
/// the ADR-0011 disclosure is the middle of this file rather than a footnote to it.
/// <para>
/// A pure function of the request, like <c>robots.txt</c>: nothing here reads the
/// database, and no per-entity links either, because the sitemap is already the honest
/// answer to "what are all the URLs" and a second one here would be a second list to keep
/// true. That does not make it outage-proof — the output cache's base policy varies on
/// the data version, so this path asks the database the same single-row question every
/// other one does. Built from the request host for the reason #97 gives: behind two
/// proxies the literal host is <c>web:8080</c>.
/// </para>
/// <para>
/// The convention is a proposal with no RFC and no obliged consumer, the same standing as
/// the <c>Content-Signal:</c> line beside it. Shipped on the same reasoning: stating the
/// position is the point.
/// </para>
/// </remarks>
public static class LlmsTxt
{
    /// <summary>The markdown served at <c>/llms.txt</c>, with absolute links to <paramref name="baseUri"/>.</summary>
    public static string For(string baseUri) => $"""
        # WPBL Stats

        > Unofficial statistical reference for the Women's Pro Baseball League, derived from
        > the league's own public live-stats feed: standings, the full schedule, box scores
        > with play-by-play, sortable leaderboards, and a season line for every player who
        > has appeared in a game. A fan project, not affiliated with or endorsed by the
        > league.

        ## Citing a figure from this site

        Every batting and pitching figure here is one of two things, and which of the two is
        said once per page rather than beside each figure:

        - **This site's own line**, rebuilt from the league's play-by-play, play by play, and
          proved to agree exactly with the official box score totals for the same game.
        - **The league's own figure**, published where that proof failed — so the number is
          still there, and it is the league's rather than ours.

        A page whose season totals, leaderboards or game logs draw on the second kind
        carries a notice at the top saying so and linking to the list of games it means. A
        figure quoted away from its page leaves that notice behind, so cite that list
        alongside the number, or say that the distinction exists.

        Nothing here is hand-adjusted. No figure is ever supplied by a person to fill a gap
        that neither the play-by-play nor the box score carried, and explaining a
        disagreement is kept separate from correcting one.

        Fielding sits outside the two kinds: it is taken from the league's box score and
        never rebuilt here, so a fielding figure is always the league's.

        A box score on a game's own page is the league's box score as published, whichever
        way the check came out. Nothing on it is rebuilt, so nothing on it needs this
        caveat.

        ## Pages

        - [League overview]({baseUri}/): the standings — the league's own table, ingested
          rather than computed here — and the full season schedule.
        - [Batting leaders]({baseUri}/leaders/batting): sortable season batting leaderboards.
        - [Pitching leaders]({baseUri}/leaders/pitching): sortable season pitching leaderboards.
        - [About]({baseUri}/about): what the site is, where its numbers come from, and how
          they are checked.
        - [Games publishing the league's figures]({baseUri}/quarantine): every game whose
          lines could not be proved, what disagreed in each, and the raw figures on both
          sides.

        ## Players, teams and games

        One page each, named by the league feed's own identifier: `{baseUri}/players/<id>`,
        `{baseUri}/teams/<id>`, `{baseUri}/games/<id>`. They are not listed here because
        the set grows with the season and a second list would go stale. The feed gives a
        player a new identifier when she changes team and again for the postseason; she
        still has one page, and each of her other identifiers redirects to it. The feed gives
        a club a new identifier for the postseason too; the club has one page, and its
        postseason identifier redirects to it.

        - [Sitemap]({baseUri}/sitemap.xml): every player, team and game URL.

        ## Terms

        - **Unofficial**: this site is not the league's, and the league does not endorse it.
        - **Derived**: read out of the league's own feed. The site records each response
          verbatim before anything parses it, and every page traces back to a specific
          captured response.

        """;
}
