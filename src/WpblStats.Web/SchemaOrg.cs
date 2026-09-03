using System.Globalization;
using System.Text.Json;
using WpblStats.Core.Domain;

namespace WpblStats.Web;

/// <summary>
/// The schema.org node an entity page describes itself with, as JSON-LD (issue #179).
/// One node per page, built from the same fields the page already renders in prose, so a
/// reader and an answer engine are told the same things about the same subject.
/// </summary>
/// <remarks>
/// Two rules decide what is in here, and both are about not saying more than the page does.
/// <para>
/// **A field the feed left empty is omitted, never emptied.** Half the player directory has
/// no portrait and no hometown (issue #33), and a <c>Person</c> carrying <c>"image": ""</c>
/// is a claim the page itself declines to make. <see cref="Node"/> drops every absent field
/// rather than writing a blank one, which is why the builders below can pass fields
/// unconditionally.
/// </para>
/// <para>
/// **No stat figures.** Since ADR-0011 every published figure carries a line source, and a
/// page says once whose figures it is showing. JSON-LD has nowhere to hang that qualifier,
/// so a batting average in a structured node would be the one number on this site that
/// travels without its provenance. The tables keep the figures.
/// </para>
/// </remarks>
public static class SchemaOrg
{
    /// <summary>The league as its own site names it — what a club and a game belong to.</summary>
    private const string LeagueName = "Women's Pro Baseball League";

    private const string Sport = "Baseball";

    /// <summary>
    /// Escapes <c>&lt;</c>, <c>&gt;</c> and <c>&amp;</c> as <c>\uXXXX</c>, which is the
    /// default and the reason this needs no encoder of its own: the node is written inside
    /// a <c>&lt;script&gt;</c> element, where an unescaped <c>&lt;/script&gt;</c> anywhere
    /// in a player's biography or a venue's name would end the element early.
    /// </summary>
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    public static string Serialize(IReadOnlyDictionary<string, object?> node) =>
        JsonSerializer.Serialize(node, Options);

    /// <summary>
    /// A player, and the club she is on if this season's lines name one — the same club the
    /// identity strip prints, taken from the caller rather than looked up again here.
    /// </summary>
    public static IReadOnlyDictionary<string, object?> ForPlayer(Player player, Team? team, string baseUri) =>
        Node("Person",
            ("name", Display.PlayerLabel(player)),
            ("url", Absolute(baseUri, $"/players/{player.ProviderId}")),
            ("image", player.PortraitUrl),
            // No birthDate. The page prints her age and not her date of birth, and the
            // rule this module works to is that it says what the page says — a structured
            // node is not the place to publish a personal datum the page withholds.
            ("homeLocation", Hometown(player)),
            ("memberOf", team is null ? null : TeamReference(team, baseUri)),
            // Her own accounts and her page on the league's site: the links that let an
            // answer engine tell one player of a common name from another. All four
            // socials are published URLs on the league's directory record (issue #33).
            ("sameAs", Urls(player.LeagueProfileUrl, player.Instagram, player.Twitter, player.TikTok, player.YouTube)));

    public static IReadOnlyDictionary<string, object?> ForTeam(Team team, string baseUri) =>
        Node("SportsTeam",
            ("name", Display.TeamLabel(team)),
            ("url", Absolute(baseUri, $"/teams/{team.ProviderId}")),
            ("sport", Sport),
            ("logo", team.LogoUrl),
            ("memberOf", League()),
            ("sameAs", Urls(team.LeagueProfileUrl)));

    /// <summary>
    /// A game. <c>eventStatus</c> is deliberately absent: schema.org offers cancelled,
    /// postponed, rescheduled and moved-online, and nothing for the ordinary case of a game
    /// that has been played — so every value it could carry here would be a wrong one.
    /// </summary>
    public static IReadOnlyDictionary<string, object?> ForGame(Game game, string baseUri) =>
        Node("SportsEvent",
            ("name", $"{Display.TeamLabel(game.AwayTeam)} at {Display.TeamLabel(game.HomeTeam)}"),
            ("url", Absolute(baseUri, $"/games/{game.ProviderId}")),
            ("sport", Sport),
            // Corrected at ingest and written with its offset, which is the whole of what
            // this site knows about when the game starts (api-recon caveat 22).
            ("startDate", game.ScheduledStart?.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)),
            ("homeTeam", game.HomeTeam is null ? null : TeamReference(game.HomeTeam, baseUri)),
            ("awayTeam", game.AwayTeam is null ? null : TeamReference(game.AwayTeam, baseUri)),
            // The league's venue record only. The feed's own venue strings are blank on 29
            // of 33 games and disagree with each other on the rest (api-recon caveat 5), so
            // they are not rendered on the page either.
            ("location", game.LeagueVenue is null ? null : Place(game.LeagueVenue)),
            ("organizer", League()));

    private static IReadOnlyDictionary<string, object?> League() =>
        Node("SportsOrganization", ("name", LeagueName), ("sport", Sport));

    /// <summary>
    /// A club named inside another node — enough to identify it and a link to the page that
    /// says the rest, rather than a second copy of the club's own node.
    /// </summary>
    private static IReadOnlyDictionary<string, object?> TeamReference(Team team, string baseUri) =>
        Node("SportsTeam",
            ("name", Display.TeamLabel(team)),
            ("url", Absolute(baseUri, $"/teams/{team.ProviderId}")));

    /// <summary>
    /// As much of where she is from as the league recorded — city, state and country are
    /// each missing for some players, the same shape <see cref="Display.HometownLabel"/>
    /// renders. A player it recorded no part of drops out twice over: the address is
    /// empty, so the Place is, so <see cref="ForPlayer"/> writes no <c>homeLocation</c>.
    /// </summary>
    private static IReadOnlyDictionary<string, object?> Hometown(Player player) =>
        Node("Place",
            ("address", Node("PostalAddress",
                ("addressLocality", player.HometownCity),
                ("addressRegion", player.HometownState),
                ("addressCountry", player.HometownCountry))));

    /// <summary>
    /// The stadium. The address goes out as one string rather than a broken-up
    /// <c>PostalAddress</c>, because the league publishes it as one — "1415 N Grand Ave E,
    /// Springfield, IL 62702, United States" already contains the city and the state, so
    /// filling <c>addressLocality</c> beside it would say each of them twice. Same call
    /// <see cref="Display.VenueLocation"/> makes for the same reason, and schema.org takes
    /// a plain string here.
    /// </summary>
    private static IReadOnlyDictionary<string, object?> Place(Venue venue) =>
        Node("Place",
            ("name", venue.Name),
            ("address", Display.VenueLocation(venue)),
            ("hasMap", venue.MapUrl),
            ("url", venue.LeagueProfileUrl));

    /// <summary>The links that are actually there, in the order given; null when none are.</summary>
    private static string[]? Urls(params string[] candidates)
    {
        var present = candidates.Where(url => url.Length > 0).ToArray();
        return present.Length == 0 ? null : present;
    }

    private static string Absolute(string baseUri, string path) => new Uri(new Uri(baseUri), path).ToString();

    /// <summary>
    /// A node with its <c>@type</c> first and every absent field left out — null, an empty
    /// string, or a nested node that came back with nothing but a <c>@type</c> of its own.
    /// That last case is why absence cascades: a <c>Place</c> whose address the league
    /// never recorded is itself absent, rather than a location naming nowhere.
    /// </summary>
    private static Dictionary<string, object?> Node(string type, params (string Key, object? Value)[] fields)
    {
        var node = new Dictionary<string, object?> { ["@type"] = type };
        foreach (var (key, value) in fields)
        {
            if (value is null or "" || value is Dictionary<string, object?> { Count: 1 })
                continue;
            node[key] = value;
        }

        return node;
    }

    /// <summary>
    /// The one node a page emits, with the context declaration a bare node has no meaning
    /// without. Separate from <see cref="Node"/> because a nested node must not repeat it.
    /// </summary>
    public static IReadOnlyDictionary<string, object?> Document(IReadOnlyDictionary<string, object?> node)
    {
        var document = new Dictionary<string, object?> { ["@context"] = "https://schema.org" };
        foreach (var (key, value) in node)
            document[key] = value;

        return document;
    }
}
