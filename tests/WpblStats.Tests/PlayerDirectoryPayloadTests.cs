using System.Text.Json;
using WpblStats.Core.League;

namespace WpblStats.Tests;

/// <summary>
/// Parsing the league's WordPress player directory: the second source, joined to the
/// stats feed on <c>stats_player_id</c> (docs/api-recon.md § "Player bios and portraits").
/// No HTTP, no database — the payload in, the records out.
/// </summary>
public sealed class PlayerDirectoryPayloadTests
{
    private const string Fixture = "wp-players-20260805T190528Z.json";

    private static PlayerDirectoryPayload Parse() =>
        PlayerDirectoryPayload.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", Fixture)));

    private static LeaguePlayerRecord Record(string statsPlayerId) =>
        Parse().Players.Single(p => p.StatsPlayerId == statsPlayerId);

    [Fact]
    public void RecordsWithoutAStatsPlayerId_AreKeptBySlugAndCounted()
    {
        var payload = Parse();

        // Mostly drafted-but-unsigned players, but not only: four signed women have played
        // under ids their record never names, and an alias reaches a record like that by
        // its slug (docs/api-recon.md caveat 53).
        var baxter = Assert.Single(payload.Players, player => player.StatsPlayerId == "");
        Assert.Equal("emily-baxter", baxter.Slug);
        Assert.Equal("Emily Baxter", baxter.Name);
        Assert.Equal(1, payload.WithoutStatsId);
        Assert.Equal(5, payload.Players.Count);
        Assert.Equal(0, payload.Unreadable);
    }

    [Fact]
    public void ARecordWhoseFieldsArriveUnformatted_IsUnreadable_NotARecordWithNoId()
    {
        // Since 2026-11-12 the league serves ACF fields as bare scalars, and the headshot
        // as an attachment id with no URL anywhere (docs/api-recon.md caveat 54). Read as
        // the formatted shape, every field is empty — which, for a record with a slug,
        // would look like a sid-less record with no portrait and blank out a good one.
        var json = """
            [{"slug": "paloma-benach", "link": "https://example.test/players/paloma-benach/",
              "title": {"rendered": "Paloma Benach"},
              "acf": {"headshot": 8032, "first_name": "Paloma", "last_name": "Benach",
                      "stats_player_id": ""}}]
            """;

        var payload = PlayerDirectoryPayload.Parse(json);

        Assert.Empty(payload.Players);
        Assert.Equal(1, payload.Unreadable);
    }

    [Fact]
    public void ARecordCarriesTheBiographyTheStatsFeedNeverHad()
    {
        var gianelloni = Record("v3d0akr1chosb9hc");

        Assert.Equal("Amanda Gianelloni", gianelloni.Name);
        Assert.StartsWith("https://i0.wp.com/", gianelloni.PortraitUrl);
        Assert.Contains("Gianelloni", gianelloni.Bio);
        Assert.Equal(new DateOnly(1997, 2, 17), gianelloni.Birthdate);
        Assert.Equal("New Orleans", gianelloni.HometownCity);
        Assert.Equal("Louisiana", gianelloni.HometownState);
        Assert.Equal("USA", gianelloni.HometownCountry);
        Assert.Equal("5", gianelloni.Jersey);
        Assert.Equal("2B", gianelloni.PrimaryPosition);
        Assert.Equal(
            "https://www.womensprobaseballleague.com/players/amanda-gianelloni/",
            gianelloni.ProfileUrl);
    }

    [Fact]
    public void BirthdatesArriveInTwoFormats_AndBothParse()
    {
        // The same ACF field is stored as yyyyMMdd for some players and yyyy-MM-dd for
        // others (docs/api-recon.md caveat 18).
        Assert.Equal(new DateOnly(1997, 2, 17), Record("v3d0akr1chosb9hc").Birthdate);
        Assert.Equal(new DateOnly(1998, 7, 5), Record("5htcb87cbshse09e").Birthdate);
    }

    [Fact]
    public void TheLeagueSpellsNamesTheFeedCorrupts()
    {
        // The feed serves "Ma??ka Dumais" for this id; the league's own record is right.
        Assert.Equal("Maïka Dumais", Record("lx8fhakk17z85naw").Name);
        // …and "Maggie Fox", where the league says Foxx (caveat 17).
        Assert.Equal("Maggie Foxx", Record("v4hgumauqrlhu8cl").Name);
    }

    [Fact]
    public void HalfTheRosterHasNoBio_AndThatIsNotAParseFailure()
    {
        var dumais = Record("lx8fhakk17z85naw");

        Assert.Equal("", dumais.Bio);
        Assert.NotEqual("", dumais.PortraitUrl);
    }

    [Fact]
    public void SocialHandles_AreNormalizedToOneCanonicalUrlPerPlatform()
    {
        var gianelloni = Record("v3d0akr1chosb9hc");

        Assert.Equal("https://instagram.com/Amandagianelloni", gianelloni.Instagram);
        // Stored as "https://x.com/@Amandaagee06" — the @ is not part of an x.com path.
        Assert.Equal("https://x.com/Amandaagee06", gianelloni.Twitter);
        Assert.Equal("https://tiktok.com/@Amandagianelloni", gianelloni.TikTok);
        Assert.Equal("", gianelloni.YouTube);
    }

    [Theory]
    // A name typed into a URL field, and a placeholder dash: neither is a handle.
    [InlineData("instagram_account", "https://instagram.com/Rosi del Castillo", "")]
    [InlineData("twitter_account", "https://x.com/@-", "")]
    // A video link is not a channel, and a bare word could be either.
    [InlineData("youtube_account", "https://www.youtube.com/watch?v=Gr0ymIwXG6A", "")]
    [InlineData("youtube_account", "Raineferiapadgham", "")]
    // What a good one looks like: tracking query stripped, handle kept.
    [InlineData("youtube_account", "https://youtube.com/@hinano_baseball?si=Tp-K6598cPEIS6TY",
        "https://youtube.com/@hinano_baseball")]
    [InlineData("instagram_account", "https://instagram.com/madison.willan", "https://instagram.com/madison.willan")]
    public void JunkInASocialField_IsDroppedRatherThanLinked(string field, string stored, string expected)
    {
        var json = JsonSerializer.Serialize(new[]
        {
            new Dictionary<string, object>
            {
                ["link"] = "https://example.test/players/x/",
                ["acf"] = new Dictionary<string, object>
                {
                    ["stats_player_id"] = new Dictionary<string, object> { ["value"] = "abc123" },
                    [field] = new Dictionary<string, object> { ["value"] = stored },
                },
            },
        });

        var player = PlayerDirectoryPayload.Parse(json).Players.Single();

        var links = new[] { player.Instagram, player.Twitter, player.TikTok, player.YouTube };
        Assert.Equal(expected, links.SingleOrDefault(link => link.Length > 0) ?? "");
    }

    [Fact]
    public void APayloadThatIsNotAnArrayOfRecords_FailsLoudly()
    {
        // WordPress answers an error as an object, not an array; ingest must not read
        // that as "the roster is empty" and quietly change nothing.
        Assert.Throws<FormatException>(() =>
            PlayerDirectoryPayload.Parse("""{"code":"rest_post_invalid_page_number"}"""));
    }
}
