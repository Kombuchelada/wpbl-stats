using System.Text.RegularExpressions;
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

    /// <summary>
    /// The whole season as the feed served it on 2026-09-04, in the two pages one poll
    /// takes past the fiftieth entry (api-recon caveat 48) — every regular-season game the
    /// league's records name, so what does not join below did not fail to.
    /// </summary>
    private const string WholeSeasonFirstPage = "games-index-20260904T003617Z-000000.json";

    private const string WholeSeasonTailPage = "games-index-20260904T003617Z-000050.json";

    /// <summary>
    /// The league's records of 2026-08-10. Its first entry is <c>Playoffs Game 1</c>,
    /// posted a month before it is played and filled in with nothing but a date: no stats
    /// game id, no time, neither team.
    /// </summary>
    private const string RecordsIncludingAPlayoffFixture = "wp-games-20260810T132353Z.json";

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

    /// <summary>
    /// The count of records that joined to nothing reaches a page (issue #210, ADR-0012).
    /// The whole of the 2026 schedule is in the database here, so the one record left over
    /// is the postseason fixture the league posted in August and has yet to fill in — the
    /// expected miss, and the reason the number is worth rendering at all: it is only by
    /// being visible that it can be noticed changing.
    /// </summary>
    [Fact]
    public async Task ARecordThatJoinsToNoGame_IsCountedOnAPageAReaderCanSee()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(WholeSeasonFirstPage);
        await site.IngestGamesIndexAsync(WholeSeasonTailPage);
        await site.IngestLeagueRecordsAsync(Venues, Teams, RecordsIncludingAPlayoffFixture);

        var html = await site.GetPageAsync("/about");

        Assert.Contains("data-league-game-records=\"31\"", html);
        Assert.Contains("data-unmatched-league-games=\"1\"", html);
    }

    /// <summary>
    /// And says so as a state rather than a fault. The eleven postseason fixtures will sit
    /// here for weeks with nothing wrong (api-recon caveat 2), so the copy around the number
    /// may not read as an alarm — this pins the register the same way
    /// <c>AboutPageTests</c> pins the disclosure's.
    /// </summary>
    [Fact]
    public async Task TheCountOfRecordsThatJoinedToNothing_ReadsAsInformationAndNotAsAFault()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(WholeSeasonFirstPage);
        await site.IngestGamesIndexAsync(WholeSeasonTailPage);
        await site.IngestLeagueRecordsAsync(Venues, Teams, RecordsIncludingAPlayoffFixture);

        var prose = Regex.Replace(await site.GetPageAsync("/about"), @"\s+", " ");

        Assert.Contains("one is not yet joined to a game here", prose);
        Assert.DoesNotMatch(
            new Regex(@"error|fail\w*|wrong|missing|broken", RegexOptions.IgnoreCase),
            Regex.Match(prose, @"<p data-league-game-records[^>]*>.*?</p>").Value);
    }

    /// <summary>
    /// A site that has read no league records claims nothing. The count is a fact about a
    /// collection that has been read, and "0 of 0" is not that fact — it is the shape of a
    /// site whose league capture has never run, which a reader must not be shown as though
    /// every record joined.
    /// </summary>
    [Fact]
    public async Task BeforeAnyLeagueRecordsAreRead_ThePageOffersNoCount()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var html = await site.GetPageAsync("/about");

        Assert.DoesNotContain("data-unmatched-league-games", html);
    }
}
