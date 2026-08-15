using WpblStats.Core.League;

namespace WpblStats.Tests;

/// <summary>
/// Parsing the league's WordPress game, venue and team records — the second source's
/// other three collections (docs/api-recon.md § "The league's game records"). No HTTP, no
/// database: the payload in, the records out.
/// </summary>
public sealed class LeagueRecordPayloadTests
{
    private const string GamesFixture = "wp-games-20260807T212528Z.json";
    private const string VenuesFixture = "wp-venues-20260807T212528Z.json";
    private const string TeamsFixture = "wp-teams-20260807T212528Z.json";

    private static string Read(string fixtureFileName) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureFileName));

    private static LeagueGamePayload Games() => LeagueGamePayload.Parse(Read(GamesFixture));

    private static LeagueGameRecord Game(string date) =>
        Games().Games.First(g => g.Date == DateOnly.ParseExact(date, "yyyyMMdd"));

    [Fact]
    public void AFinalGame_CarriesTheJoinKeyTheLeagueBackfilledAtFinality()
    {
        // stats_game_id was empty on every record when #76 was filed and is now filled on
        // exactly the games that have gone final — so the strong join exists precisely
        // where the record is worth having.
        var opener = Game("20260801");

        Assert.Equal("8alsgvzc90ypwphl", opener.StatsGameId);
        Assert.Equal("final", opener.Status);
    }

    [Fact]
    public void AScheduledGame_HasNoJoinKeyAndMustBeMatchedOnDateAndTeams()
    {
        var scheduled = Game("20260820");

        Assert.Equal("", scheduled.StatsGameId);
        Assert.Equal("5233", scheduled.AwayTeamPostId);
        Assert.Equal("2485", scheduled.HomeTeamPostId);
    }

    [Fact]
    public void TheStart_IsTheLeaguesWallClockInTheVenuesOwnZone()
    {
        // The whole point of the collection: game_time is local to game_timezone, which is
        // what the feed mangles (api-recon caveat 22). 18:30 Central is 23:30Z in August.
        Assert.Equal(
            new DateTimeOffset(2026, 8, 20, 23, 30, 0, TimeSpan.Zero),
            Game("20260820").Start);

        // And 17:00 Central on the opener, which the feed served as 21:00Z — correct
        // there, because that entry is one of the four carrying the venue's own zone.
        Assert.Equal(
            new DateTimeOffset(2026, 8, 1, 22, 0, 0, TimeSpan.Zero),
            Game("20260801").Start);
    }

    [Fact]
    public void TwoGamesOnOneDate_AreToldApartByTheirTeams()
    {
        var doubleDate = Games().Games
            .Where(g => g.Date == new DateOnly(2026, 8, 8))
            .OrderBy(g => g.Start)
            .ToList();

        Assert.Equal(2, doubleDate.Count);
        Assert.Equal(("2485", "5233"), (doubleDate[0].AwayTeamPostId, doubleDate[0].HomeTeamPostId));
        Assert.Equal(("5222", "5229"), (doubleDate[1].AwayTeamPostId, doubleDate[1].HomeTeamPostId));
    }

    [Fact]
    public void ARecordWithNoTimeAndNoTeams_ParsesWithoutAStart()
    {
        // The league publishes a placeholder for the season's last date. It is a record,
        // not a failure — nothing can join it, and nothing should throw over it.
        var placeholder = Game("20260909");

        Assert.Null(placeholder.Start);
        Assert.Equal("", placeholder.AwayTeamPostId);
    }

    [Fact]
    public void TicketsAndWatchLinks_ComeThroughAsUrls()
    {
        var scheduled = Game("20260820");

        Assert.Equal("on_sale", scheduled.TicketStatus);
        Assert.StartsWith("https://www.ticketreturn.com/", scheduled.TicketUrl);
        Assert.StartsWith("https://www.espn.com/watch/", scheduled.WatchEspnPlusUrl);
        Assert.Equal("https://www.youtube.com/@wpbl_official", scheduled.WatchYouTubeUrl);
    }

    [Fact]
    public void TheFieldsIssue76WasFiledFor_AreDeclaredAndEmptyOnEveryRecord()
    {
        // The finding that reshaped #76: attendance, duration, weather, MVP, recap,
        // notable moments and all four pitcher-of-record fields are ACF fields the league
        // built the form for and has never filled in — including on the opener, which went
        // final days before this fixture was captured and whose other fields the league
        // did come back and fill in. This is the tripwire: the day the league publishes any
        // of them, this list gets shorter and the test fails, which is the day the
        // ticket's original scope becomes buildable.
        string[] neverPublished =
        [
            "attendance", "game_duration", "weather_conditions", "game_mvp",
            "player_of_game_note", "notable_moments", "game_recap", "away_starting_pitcher",
            "home_starting_pitcher", "winning_pitcher", "losing_pitcher", "save_pitcher",
        ];

        Assert.All(Games().Games, game => Assert.Equal(neverPublished, game.UnpublishedFields));
    }

    [Fact]
    public void TheVenue_IsTheStadiumTheFeedNeverNamesConsistently()
    {
        var venue = LeagueVenuePayload.Parse(Read(VenuesFixture)).Venues.Single();

        Assert.Equal("5769", venue.PostId);
        Assert.Equal("Robin Roberts Stadium", venue.Name);
        Assert.Equal("1415 N Grand Ave E, Springfield, IL 62702, United States", venue.Address);
        Assert.Equal("Springfield", venue.City);
        Assert.Equal("IL", venue.State);
        Assert.Equal(5000, venue.Capacity);
        Assert.StartsWith("https://www.google.com/maps/", venue.MapUrl);
        Assert.Equal(
            "https://www.womensprobaseballleague.com/venues/robin-roberts-stadium/",
            venue.ProfileUrl);
    }

    [Fact]
    public void ATeamRecord_CarriesThePrestoTeamIdAndTheLeaguesOwnIdentity()
    {
        var teams = LeagueTeamPayload.Parse(Read(TeamsFixture)).Teams;
        var newYork = teams.Single(t => t.PostId == "5233");

        Assert.Equal(4, teams.Count);
        Assert.Equal("fttth861nft1j2s7", newYork.StatsTeamId);
        Assert.Equal("NY", newYork.Abbreviation);
        Assert.Equal("#091c47", newYork.PrimaryColor);
        Assert.Equal("#4aa6d9", newYork.SecondaryColor);
    }

    [Fact]
    public void ATeamsLogo_IsReadOffTheRenderedImg_BecauseTheFieldsOwnValueIsAnAttachmentId()
    {
        // team_logo.value is "6784" — a WordPress attachment id, and no endpoint turns
        // that into a URL without a second request per team (api-recon caveat 35). The
        // only place the URL exists is the rendered <img> in simple_value_formatted, whose
        // entities have to be decoded on the way out (&amp; between the query params).
        var newYork = LeagueTeamPayload.Parse(Read(TeamsFixture)).Teams.Single(t => t.PostId == "5233");

        Assert.Equal(
            "https://i0.wp.com/www.womensprobaseballleague.com/wp-content/uploads/2026/07/"
            + "ny-white-logo.png?fit=300%2C300&quality=80&ssl=1",
            newYork.LogoUrl);
    }

    [Fact]
    public void EveryClubPublishesALogo_AndNoneOfThemIsTheAttachmentId()
    {
        var teams = LeagueTeamPayload.Parse(Read(TeamsFixture)).Teams;

        Assert.All(teams, team => Assert.StartsWith("https://i0.wp.com/", team.LogoUrl));
    }

    [Fact]
    public void ATeamWithNoLogo_HasNoLogoUrlRatherThanABrokenImage()
    {
        // A logo can be absent, emptied, or withdrawn — the field is not required on the
        // league's own form. Every shape of "no logo" has to read as no logo, because the
        // alternative renders a broken image on the standings table.
        const string json = """
            [
              { "id": 1, "acf": { "stats_team_id": { "value": "aaa" },
                                  "team_logo": { "value": "", "simple_value_formatted": "" } } },
              { "id": 2, "acf": { "stats_team_id": { "value": "bbb" } } },
              { "id": 3, "acf": { "stats_team_id": { "value": "ccc" },
                                  "team_logo": { "value": "6784", "simple_value_formatted": "6784" } } }
            ]
            """;

        Assert.All(LeagueTeamPayload.Parse(json).Teams, team => Assert.Equal("", team.LogoUrl));
    }
}
