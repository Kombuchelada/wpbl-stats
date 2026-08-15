using Microsoft.EntityFrameworkCore;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The league's own game records as they reach the database and a page: archived by
/// capture, joined to the games the stats feed produced, and rendered as the stadium, the
/// start, and where to buy a ticket (issue #76).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class LeagueGameRecordTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string Venues = "wp-venues-20260807T212528Z.json";
    private const string Teams = "wp-teams-20260807T212528Z.json";
    private const string Games = "wp-games-20260807T212528Z.json";

    /// <summary>The opener — final, and the league has backfilled its Presto id.</summary>
    private const string OpenerId = "8alsgvzc90ypwphl";

    /// <summary>Aug 20, still to be played: no id on its record, so it joins on date and teams.</summary>
    private const string ScheduledId = "zt2mnfuxzjr3dbaw";

    private static async Task<SiteHarness> StartWithRecordsAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestLeagueRecordsAsync(Venues, Teams, Games);
        return site;
    }

    [Fact]
    public async Task AFinalGame_JoinsOnTheIdTheLeaguePublished()
    {
        await using var site = await StartWithRecordsAsync(postgres);

        var venue = await site.QueryAsync(async db => await db.Games
            .Where(g => g.ProviderId == OpenerId)
            .Select(g => g.LeagueVenue!.Name)
            .SingleAsync());

        Assert.Equal("Robin Roberts Stadium", venue);
    }

    [Fact]
    public async Task AGameStillToBePlayed_JoinsOnItsDateAndItsTwoTeams()
    {
        // Its record carries no stats_game_id — the league fills that in at finality — so
        // the only thing identifying it is 20260820, New York away, Boston at home.
        await using var site = await StartWithRecordsAsync(postgres);

        var start = await site.QueryAsync(async db => await db.Games
            .Where(g => g.ProviderId == ScheduledId)
            .Select(g => g.LeagueStart)
            .SingleAsync());

        Assert.Equal(new DateTimeOffset(2026, 8, 20, 23, 30, 0, TimeSpan.Zero), start);
    }

    [Fact]
    public async Task TheLeaguesStart_BecomesTheStartTheSiteRenders()
    {
        await using var site = await StartWithRecordsAsync(postgres);

        var (scheduled, league) = await site.QueryAsync(async db => await db.Games
            .Where(g => g.ProviderId == ScheduledId)
            .Select(g => new ValueTuple<DateTimeOffset?, DateTimeOffset?>(g.ScheduledStart, g.LeagueStart))
            .SingleAsync());

        Assert.Equal(league, scheduled);
    }

    [Fact]
    public async Task AGameTheLeagueHasNoRecordOf_KeepsItsFeedOnlyStart()
    {
        // The fixture holds five of the season's records; every other game in the schedule
        // is one the collection says nothing about, and must be untouched by it.
        await using var site = await StartWithRecordsAsync(postgres);

        var untouched = await site.QueryAsync(async db => await db.Games
            .Where(g => g.ProviderId == "qk2oug9ikob2a1hl")
            .Select(g => new { g.LeagueStart, g.LeagueVenueId, g.ScheduledStart })
            .SingleAsync());

        Assert.Null(untouched.LeagueStart);
        Assert.Null(untouched.LeagueVenueId);
        // Still the curated correction of the feed's own value: 23:30Z, its entry being
        // one of the four that names the venue's zone.
        Assert.Equal(new DateTimeOffset(2026, 8, 2, 23, 30, 0, TimeSpan.Zero), untouched.ScheduledStart);
    }

    [Fact]
    public async Task TwoGamesOnOneDate_EachGetTheirOwnRecord()
    {
        // Aug 8 is a two-game date: Boston at New York at 13:00 and Los Angeles at San
        // Francisco at 18:30. A date join alone could not tell them apart; the teams can.
        await using var site = await StartWithRecordsAsync(postgres);

        var starts = await site.QueryAsync(async db => await db.Games
            .Where(g => g.ProviderId == "3cqcsl5hdrdcd85s" || g.ProviderId == "r2eioirzu8zu8jfp")
            .OrderBy(g => g.LeagueStart)
            .Select(g => g.LeagueStart)
            .ToListAsync());

        Assert.Equal(
            [
                new DateTimeOffset(2026, 8, 8, 18, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 8, 8, 23, 30, 0, TimeSpan.Zero),
            ],
            starts);
    }

    [Fact]
    public async Task ReIngestingTheSameRecords_ChangesNothing()
    {
        await using var site = await StartWithRecordsAsync(postgres);
        var before = await site.QueryAsync(async db => await db.Games
            .OrderBy(g => g.ProviderId)
            .Select(g => new { g.ProviderId, g.LeagueStart, g.LeagueVenueId, g.TicketUrl })
            .ToListAsync());

        await site.IngestLeagueRecordsAsync(Venues, Teams, Games);

        var after = await site.QueryAsync(async db => await db.Games
            .OrderBy(g => g.ProviderId)
            .Select(g => new { g.ProviderId, g.LeagueStart, g.LeagueVenueId, g.TicketUrl })
            .ToListAsync());
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task TheTeamRecords_CarryThePrestoIdTheGameJoinDependsOn()
    {
        await using var site = await StartWithRecordsAsync(postgres);

        var newYork = await site.QueryAsync(async db => await db.Teams
            .Where(t => t.ProviderId == "fttth861nft1j2s7")
            .Select(t => new { t.LeaguePostId, t.Abbreviation, t.Name })
            .SingleAsync());

        Assert.Equal("5233", newYork.LeaguePostId);
        Assert.Equal("NY", newYork.Abbreviation);
        // The feed stays the naming authority: the league's record says "New York" alone.
        Assert.Equal("New York Heights", newYork.Name);
    }

    [Fact]
    public async Task TheTeamRecords_CarryTheLogoTheSiteHotlinks()
    {
        await using var site = await StartWithRecordsAsync(postgres);

        var logo = await site.QueryAsync(async db => await db.Teams
            .Where(t => t.ProviderId == "fttth861nft1j2s7")
            .Select(t => t.LogoUrl)
            .SingleAsync());

        Assert.StartsWith("https://i0.wp.com/", logo);
        Assert.EndsWith("ny-white-logo.png?fit=300%2C300&quality=80&ssl=1", logo);
    }

    [Fact]
    public async Task TheBoxScore_NamesTheStadiumTheFeedNeverDid()
    {
        await using var site = await StartWithRecordsAsync(postgres);

        var html = await site.GetPageAsync($"/games/{OpenerId}");

        Assert.Contains("data-game-venue", html);
        Assert.Contains("Robin Roberts Stadium", html);
        Assert.Contains("Springfield, IL", html);
        Assert.Contains("Capacity 5,000", html);
    }

    [Fact]
    public async Task AGameStillToBePlayed_OffersTicketsAndWaysToWatch()
    {
        await using var site = await StartWithRecordsAsync(postgres);

        var html = await site.GetPageAsync($"/games/{ScheduledId}");

        Assert.Contains("data-game-tickets", html);
        Assert.Contains("https://www.ticketreturn.com/", html);
        Assert.Contains("https://www.youtube.com/@wpbl_official", html);
    }

    [Fact]
    public async Task TheSchedule_CarriesAVenueColumn()
    {
        await using var site = await StartWithRecordsAsync(postgres);

        var html = await site.GetHomePageAsync();
        var opener = HtmlAssert.TableRow(html, "data-game-id", OpenerId);
        var noRecord = HtmlAssert.TableRow(html, "data-game-id", "qk2oug9ikob2a1hl");

        Assert.Contains("Robin Roberts Stadium", HtmlAssert.Cells(opener));
        // A game the league has no record of leaves the cell empty rather than guessing
        // from the feed's own venue strings.
        Assert.DoesNotContain("Robin Roberts Stadium", HtmlAssert.Cells(noRecord));
    }

    [Fact]
    public async Task TheVenueLine_CarriesTheStreetAddress()
    {
        await using var site = await StartWithRecordsAsync(postgres);

        var html = await site.GetPageAsync($"/games/{OpenerId}");

        Assert.Contains("1415 N Grand Ave E", html);
    }

    [Fact]
    public async Task TicketsAreOfferedOnTheLeaguesOwnWord_NotMerelyBecauseThereIsAUrl()
    {
        // ticket_status is an open vocabulary we do not control. Anything but on_sale —
        // sold out, cancelled, a word they invent next season — must not render a link
        // that tells a reader they can still buy a seat.
        await using var site = await StartWithRecordsAsync(postgres);
        await site.ExecuteAsync(async db =>
            (await db.Games.SingleAsync(g => g.ProviderId == ScheduledId)).TicketStatus = "sold_out");

        var html = await site.WaitForPageAsync(
            $"/games/{ScheduledId}", page => !page.Contains("ticketreturn.com"));

        Assert.DoesNotContain("Tickets</a>", html);
        // The ways to watch are unaffected — they are not a purchase.
        Assert.Contains("https://www.youtube.com/@wpbl_official", html);
    }

    [Fact]
    public async Task AGameAlreadyPlayed_OffersNoTickets()
    {
        // A ticket link on a finished game is an invitation to buy nothing. The league
        // leaves ticket_status at on_sale forever, so finality has to decide this here.
        await using var site = await StartWithRecordsAsync(postgres);

        var html = await site.GetPageAsync($"/games/{OpenerId}");

        Assert.DoesNotContain("data-game-tickets", html);
    }

    [Fact]
    public async Task AGameTheLeagueHasNoRecordOf_RendersWithoutAVenueLine()
    {
        await using var site = await StartWithRecordsAsync(postgres);

        var html = await site.GetPageAsync("/games/qk2oug9ikob2a1hl");

        Assert.DoesNotContain("data-game-venue", html);
        Assert.Contains("San Francisco Firebells", html);
    }
}
