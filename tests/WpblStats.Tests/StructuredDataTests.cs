using System.Text.Json;
using System.Text.RegularExpressions;
using WpblStats.Core.Domain;
using WpblStats.Tests.Harness;
using WpblStats.Web;

namespace WpblStats.Tests;

/// <summary>
/// The schema.org node an entity page describes itself with (issue #179). Two halves: what
/// reaches the page, and what <see cref="SchemaOrg"/> does with a field the league never
/// filled in — the second is asserted directly on the builder, because the shapes that
/// matter most are the ones the sample site's own data does not happen to contain.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class StructuredDataTests(PostgresFixture postgres)
{
    private const string GameId = SampleSite.GameId;
    private const string SfTeamId = SampleSite.SfTeamId;
    private const string GianelloniId = SampleSite.GianelloniId;

    [Fact]
    public async Task EveryEntityPageType_EmitsOneNode_OfTheTypeItsSubjectIs()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        foreach (var (path, type) in new[]
        {
            ($"/players/{GianelloniId}", "Person"),
            ($"/teams/{SfTeamId}", "SportsTeam"),
            ($"/games/{GameId}", "SportsEvent"),
        })
        {
            // The node is emitted from inside PageMetadata's own head block, because
            // Blazor's HeadOutlet renders only the last HeadContent a page declares — so a
            // node in a component of its own silently deletes the canonical URL and the
            // OpenGraph tags instead of joining them. Asserted here as well as in SeoTests
            // because this is the page type that would lose them.
            Assert.Contains($"<link rel=\"canonical\" href=\"http://localhost{path}\"", await site.GetPageAsync(path));

            var nodes = await NodesAsync(site, path);

            // One, not one-or-more: two nodes on a page is two answers to "what is this".
            var node = Assert.Single(nodes);
            Assert.Equal("https://schema.org", node.GetProperty("@context").GetString());
            Assert.Equal(type, node.GetProperty("@type").GetString());
            Assert.Equal($"http://localhost{path}", node.GetProperty("url").GetString());
        }
    }

    /// <summary>
    /// A reference page's subject is a category (CONTEXT.md), and there is no schema.org
    /// type for "the batting leaderboard" that would not be an invention. Asserted rather
    /// than merely left undone: the tempting next step from here is a node on every page.
    /// </summary>
    [Fact]
    public async Task AReferencePage_DescribesItselfInProseOnly()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        foreach (var path in new[] { "/", "/about", "/leaders/batting", "/leaders/pitching" })
            Assert.Empty(await NodesAsync(site, path));
    }

    [Fact]
    public async Task APlayersNode_NamesHerClubAndLinksTheAccountsThatIdentifyHer()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var node = Assert.Single(await NodesAsync(site, $"/players/{GianelloniId}"));

        Assert.Equal("Amanda Gianelloni", node.GetProperty("name").GetString());

        // The club her season lines put her on — the same one the identity strip prints,
        // off the same expression, so the two cannot come to disagree.
        var club = node.GetProperty("memberOf");
        Assert.Equal("SportsTeam", club.GetProperty("@type").GetString());
        Assert.Equal($"http://localhost/teams/{SfTeamId}", club.GetProperty("url").GetString());

        // Her page on the league's site leads, then whichever accounts the directory
        // published — the links that let an answer engine tell this player from another.
        var sameAs = node.GetProperty("sameAs").EnumerateArray().Select(url => url.GetString()!).ToList();
        Assert.NotEmpty(sameAs);
        Assert.All(sameAs, url => Assert.StartsWith("https://", url, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AGamesNode_NamesBothClubsAndWhenItStarts()
    {
        await using var site = await SampleSite.StartAsync(postgres);

        var node = Assert.Single(await NodesAsync(site, $"/games/{GameId}"));

        Assert.Equal("Baseball", node.GetProperty("sport").GetString());
        Assert.NotEqual("", node.GetProperty("homeTeam").GetProperty("name").GetString());
        Assert.NotEqual("", node.GetProperty("awayTeam").GetProperty("name").GetString());

        // Written with its offset — the corrected start, which is the whole of what the
        // site knows about when the game begins (api-recon caveat 22).
        var start = node.GetProperty("startDate").GetString()!;
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}[+-]\d{2}:\d{2}$", start);

        // The venue is the league's record and this sample site does not ingest the
        // league's records, so there is nothing to say and the field is simply absent —
        // which is the rule the builder tests below pin in general.
        Assert.False(node.TryGetProperty("location", out _));
    }

    /// <summary>
    /// The rule the whole thing turns on: half the player directory has no portrait and no
    /// hometown (issue #33), and <c>"image": ""</c> is a claim the page itself declines to
    /// make. Asserted on the builder because a player with nothing filled in is a shape the
    /// sample site may or may not contain on any given fixture.
    /// </summary>
    [Fact]
    public void AFieldTheLeagueNeverFilledIn_IsAbsentRatherThanBlank()
    {
        var bare = SchemaOrg.ForPlayer(new Player { ProviderId = "abc", CanonicalProviderId = "abc", Name = "Jane Doe" }, null, "https://wpblstats.com/");

        Assert.Equal("Jane Doe", bare["name"]);
        Assert.Equal("https://wpblstats.com/players/abc", bare["url"]);
        foreach (var absent in new[] { "image", "homeLocation", "memberOf", "sameAs" })
            Assert.False(bare.ContainsKey(absent), $"{absent} was written for a player who has none.");
    }

    /// <summary>
    /// A hometown the league recorded one part of is still a hometown; one it recorded no
    /// part of must not become an empty <c>Place</c>, which locates nobody.
    /// </summary>
    [Fact]
    public void AHometown_IsWrittenFromWhateverPartsOfItTheLeagueHas()
    {
        var partial = SchemaOrg.ForPlayer(
            new Player { ProviderId = "abc", CanonicalProviderId = "abc", Name = "Jane Doe", HometownCountry = "Japan" }, null, "https://wpblstats.com/");

        var address = ((IReadOnlyDictionary<string, object?>)partial["homeLocation"]!)["address"];
        var parts = Assert.IsType<Dictionary<string, object?>>(address);
        Assert.Equal("Japan", parts["addressCountry"]);
        Assert.False(parts.ContainsKey("addressLocality"));
    }

    /// <summary>
    /// The one way a data block in the head could become a hole: a subject whose name
    /// contains markup. The serializer escapes <c>&lt;</c> to <c>\u003C</c>, so the
    /// element cannot be closed from inside its own content.
    /// </summary>
    [Fact]
    public void ANameContainingMarkup_CannotCloseTheScriptElement()
    {
        var node = SchemaOrg.ForPlayer(
            new Player { ProviderId = "abc", CanonicalProviderId = "abc", Name = "</script><script>alert(1)</script>" }, null, "https://wpblstats.com/");

        var json = SchemaOrg.Serialize(SchemaOrg.Document(node));

        Assert.DoesNotContain("<", json, StringComparison.Ordinal);
        Assert.Contains(@"\u003C/script", json, StringComparison.Ordinal);
    }

    /// <summary>
    /// A venue is the league's record or nothing: the feed's own venue strings are blank on
    /// 29 of 33 games and disagree with each other on the rest (api-recon caveat 5), and a
    /// game carrying them is one whose <c>LeagueVenue</c> is still null.
    /// </summary>
    [Fact]
    public void AGamesLocation_ComesFromTheLeaguesVenueRecordAndNeverFromTheFeedsStrings()
    {
        var team = new Team { ProviderId = "t1", CanonicalProviderId = "t1", Name = "Bombers" };
        var game = new Game
        {
            ProviderId = "g1",
            HomeTeam = team,
            AwayTeam = new Team { ProviderId = "t2", CanonicalProviderId = "t2", Name = "Heights" },
            Venue = "Robin Roberts",
            VenueCity = "Rockford",
        };

        Assert.False(SchemaOrg.ForGame(game, "https://wpblstats.com/").ContainsKey("location"));

        // The league publishes an address as one line that already carries the city, the
        // state and the postcode, so the node carries it the same way rather than filling
        // a PostalAddress that would then say each of them twice.
        game.LeagueVenue = new Venue
        {
            LeaguePostId = "42",
            Name = "Robin Roberts Stadium",
            Address = "1401 Sandy Hollow Rd, Rockford, IL 61109, United States",
            City = "Rockford",
            State = "Illinois",
        };
        var place = Assert.IsType<Dictionary<string, object?>>(
            SchemaOrg.ForGame(game, "https://wpblstats.com/")["location"]);
        Assert.Equal("Robin Roberts Stadium", place["name"]);
        Assert.Equal("1401 Sandy Hollow Rd, Rockford, IL 61109, United States", place["address"]);
    }

    /// <summary>
    /// The cascade the builder leans on: a nested node left with nothing but its own
    /// <c>@type</c> is dropped by whatever was going to hold it, so absence propagates
    /// outwards instead of hardening into a Place that locates nowhere.
    /// </summary>
    [Fact]
    public void ANestedNodeTheLeagueFilledNothingIn_IsDroppedByWhateverWouldHaveHeldIt()
    {
        var node = SchemaOrg.ForPlayer(
            new Player { ProviderId = "abc", CanonicalProviderId = "abc", Name = "Jane Doe", HometownState = "Ohio" }, null, "https://wpblstats.com/");
        Assert.True(node.ContainsKey("homeLocation"));

        var json = SchemaOrg.Serialize(SchemaOrg.Document(node));
        Assert.DoesNotContain(@"{""@type"":""PostalAddress""}", json, StringComparison.Ordinal);
        Assert.DoesNotContain(@"{""@type"":""Place""}", json, StringComparison.Ordinal);
    }

    /// <summary>
    /// Every JSON-LD block on a page, parsed — an unparseable one fails here. The media
    /// type is matched loosely because the renderer writes the <c>+</c> as
    /// <c>&amp;#x2B;</c>, exactly as it already does for the favicon's
    /// <c>image/svg+xml</c>: correct HTML that no browser or crawler sees, and that a
    /// literal match here would trip over.
    /// </summary>
    private static async Task<IReadOnlyList<JsonElement>> NodesAsync(SiteHarness site, string path)
    {
        var html = await site.GetPageAsync(path);
        return Regex.Matches(html, """<script type="application/ld(?:\+|&#x2B;)json">(.*?)</script>""", RegexOptions.Singleline)
            .Select(match => JsonDocument.Parse(match.Groups[1].Value).RootElement)
            .ToList();
    }
}
