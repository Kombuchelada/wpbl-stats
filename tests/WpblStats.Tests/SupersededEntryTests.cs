using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;
using WpblStats.Data;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The provider abandons a game's original schedule entry shortly before first pitch and
/// mints a new id for the game that is actually played (api-recon caveat 2, issue #16).
/// The abandoned entry stays <c>Not Started</c> for ever, so without this the schedule
/// shows the same fixture twice and the dead entry has its own empty box score page.
/// A player's alias id (issue #227) is the same case for a player: a second URL for one
/// woman, redirected to her page and offered to nobody. A club's postseason team id
/// (issue #235) is the same case again, for a club.
/// </summary>
/// <remarks>
/// Everything here is asserted through what a reader or a crawler receives — rendered
/// rows, status codes, sitemap URLs — rather than on the resolver's own shape, which is
/// free to change. The fixtures are real captures spanning the Aug 8 and Aug 9 forks.
/// </remarks>
[Collection(PostgresCollection.Name)]
public sealed class SupersededEntryTests(PostgresFixture postgres)
{
    /// <summary>The Aug 3 schedule, back when the ghost still carried its team ids.</summary>
    private const string AugustThird = "games-index-20260803T031324Z.json";

    /// <summary>Aug 9, before the replacement was minted: the abandoned entry is the game.</summary>
    private const string BeforeTheFork = "games-index-20260809T013835Z.json";

    /// <summary>Aug 9 at 21:55Z: both entries exist and both read <c>Not Started</c>.</summary>
    private const string DuringTheFork = "games-index-20260809T215500Z.json";

    /// <summary>Aug 9 at 22:25Z: the replacement is in progress, the abandoned entry is not.</summary>
    private const string AfterTheFork = "games-index-20260809T222506Z.json";

    /// <summary>
    /// Aug 8 at 16:33Z, the tier-2 boundary: the abandoned entry was last touched at
    /// 16:23:57Z and its replacement was born at 16:31:53Z — eight minutes apart, both
    /// reading <c>Not Started</c>.
    /// </summary>
    private const string EightMinuteMargin = "games-index-20260808T163309Z.json";

    /// <summary>
    /// The two pages of one poll on 2026-09-04, the season having outgrown the 50 entries
    /// <c>/v1/games</c> serves when nothing asks it for more (api-recon caveat 48). The
    /// first page ends on the abandoned Aug 30 entry and the second opens with the game
    /// that was played, which is exactly the pair the truncation kept apart.
    /// </summary>
    private const string TruncatedFirstPage = "games-index-20260904T003617Z-000000.json";

    private const string TailPage = "games-index-20260904T003617Z-000050.json";

    private const string FirstPageKey = "rest/games/20260904T003617Z-000000.json";

    private const string TailPageKey = "rest/games/20260904T003617Z-000050.json";

    private const string AbandonedAugustThirtieth = "pvp728vuqo0l7sh2";

    private const string PlayedAugustThirtieth = "gstfxmwv1zkcza31";

    private const string AbandonedAugustNinth = "kjjb80bc5thdl7x0";
    private const string PlayedAugustNinth = "uqnlzivjhyjg4cj9";
    private const string AbandonedAugustEighth = "3cqcsl5hdrdcd85s";
    private const string PlayedAugustEighth = "dmgjo870o24ty4q8";

    /// <summary>The Aug 5 game that went final in place, with no replacement ever minted.</summary>
    private const string FinalInPlace = "v7zr9elz0xc5lqbw";

    /// <summary>
    /// Authored from the Aug 9 pair with the abandoned entry's clock moved past its
    /// replacement's, so that the two tiers of the rule disagree and only tier 1 is right.
    /// </summary>
    private const string TierOneDisagrees = "games-index-tier1-disagrees.json";

    /// <summary>
    /// Diana Ibarra, traded from New York to Los Angeles mid-season, and the second player
    /// id the feed minted her with the move (api-recon caveat 53). Her league record names
    /// the New York one, so that is her page and the Los Angeles id is an alias of it
    /// (issue #227) — the same kind of dead entry as an abandoned game's, for a player.
    /// </summary>
    private const string IbarraNewYorkId = "moizfkn9dtrm4vno";

    private const string IbarraLosAngelesId = "27svefz41ds4k58k";

    /// <summary>The first page of the whole regular season, which holds both her games.</summary>
    private const string WholeSeasonFirstPage = "games-index-20260904T003617Z-000000.json";

    /// <summary>
    /// LA at NY on 08-02, Ibarra in left for New York; SF at LA on 08-21, leading off for
    /// Los Angeles.
    /// </summary>
    private static readonly string[] IbarraUnderBothIds =
    [
        "boxscore-8alsgvzc90ypwphl-20260803T164856Z.json",
        "boxscore-awbrugq1q63c3uph-20260903T011806Z.json",
    ];

    /// <summary>
    /// SF at BOS on 09-11, the postseason: the provider files it under a season of its own
    /// and gives both clubs a new team id for it (api-recon caveat 55), so each club's
    /// postseason id is an alias of the one its league record names (issue #235).
    /// </summary>
    private const string PostseasonIndex = "games-index-5x0sxr7m1ntzd1z4-20260919T235354Z.json";

    private const string PostseasonBoxscore = "boxscore-5x0sxr7m1ntzd1z4-20260914T200058Z.json";
    private const string PostseasonGame = "5x0sxr7m1ntzd1z4";
    private const string SanFranciscoId = "vhubhz8li07tmgq8";
    private const string SanFranciscoPostseasonId = "r622khgeymi55fwo";
    private const string BostonId = "9f08or2mffx81409";
    private const string BostonPostseasonId = "rknw1oz8pl20apx4";

    /// <summary>
    /// Amanda Gianelloni, who has only her postseason game here, so the club her page and
    /// the players index name for her is the postseason row.
    /// </summary>
    private const string GianelloniId = "ew7ptrh3zpp8rp7o";

    private const string Venues = "wp-venues-20260807T212528Z.json";
    private const string Teams = "wp-teams-20260807T212528Z.json";

    /// <summary>The league's records of 2026-08-10: <c>stats_game_id</c> filled on all 8 games that had gone final.</summary>
    private const string ConfirmedGameRecords = "wp-games-20260810T132353Z.json";

    /// <summary>The league's records of 2026-08-07, before it had named any of the Aug 8 games.</summary>
    private const string PendingGameRecords = "wp-games-20260807T212528Z.json";

    [Fact]
    public async Task TheSchedule_ShowsEachGameOnce()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        // The Aug 3 snapshot first, so the Aug 2 entry the feed later blanks the team ids
        // of is in the database at all; the Aug 9 one carries every fork the season has had.
        await site.IngestGamesIndexAsync(AugustThird);
        await site.IngestGamesIndexAsync(AfterTheFork);

        var html = await site.GetHomePageAsync();

        // 37 entries in the feed, seven of them abandoned, 30 games in the season.
        Assert.Equal(30, HtmlAssert.GameRowCount(html));
        Assert.Equal(37, await site.QueryAsync(db => db.Games.CountAsync()));
    }

    [Fact]
    public async Task AGameThatWentFinalInPlace_IsNeverSuperseded()
    {
        // "A played game always forks" is not a rule: the Aug 5 game went Final on the id
        // it was scheduled under, and an implementation that assumed otherwise would hide
        // a real game.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(AfterTheFork);

        var html = await site.GetHomePageAsync();

        Assert.Contains($"data-game-id=\"{FinalInPlace}\"", html);
    }

    [Fact]
    public async Task BeforeTheReplacementExists_TheOriginalEntryIsTheGame()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(BeforeTheFork);

        var html = await site.GetHomePageAsync();

        Assert.Contains($"data-game-id=\"{AbandonedAugustNinth}\"", html);
        Assert.DoesNotContain($"data-game-id=\"{PlayedAugustNinth}\"", html);
    }

    [Fact]
    public async Task WhileBothEntriesReadNotStarted_OnlyTheReplacementIsRendered()
    {
        // The ambiguous window: for roughly half an hour after the fork the two entries are
        // told apart by the feed's own clock alone.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(BeforeTheFork);
        await site.IngestGamesIndexAsync(DuringTheFork);

        var html = await site.GetHomePageAsync();

        Assert.Contains($"data-game-id=\"{PlayedAugustNinth}\"", html);
        Assert.DoesNotContain($"data-game-id=\"{AbandonedAugustNinth}\"", html);
    }

    [Fact]
    public async Task OnceTheReplacementIsInProgress_OnlyItIsRendered()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(DuringTheFork);
        await site.IngestGamesIndexAsync(AfterTheFork);

        var html = await site.GetHomePageAsync();

        Assert.Contains("In Progress", GameRow(html, PlayedAugustNinth));
        Assert.DoesNotContain($"data-game-id=\"{AbandonedAugustNinth}\"", html);
    }

    [Fact]
    public async Task EightMinutesOfDaylight_IsEnoughToTellTheEntriesApart()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(EightMinuteMargin);

        var html = await site.GetHomePageAsync();

        Assert.Contains($"data-game-id=\"{PlayedAugustEighth}\"", html);
        Assert.DoesNotContain($"data-game-id=\"{AbandonedAugustEighth}\"", html);
    }

    [Fact]
    public async Task TwoRealGamesOnOneDate_AreBothRendered()
    {
        // Aug 8 is a two-game date, and both of its games forked. The fix for duplicates
        // must not eat either fixture.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(AfterTheFork);

        var html = await site.GetHomePageAsync();

        Assert.Contains($"data-game-id=\"{PlayedAugustEighth}\"", html);
        Assert.Contains("data-game-id=\"8m8qyyfytlcngh7s\"", html);
    }

    [Fact]
    public async Task ASupersededBoxscore_RedirectsPermanentlyToTheGameThatWasPlayed()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(AfterTheFork);

        var response = await site.GetWithoutRedirectsAsync($"/games/{AbandonedAugustNinth}");

        Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
        Assert.Equal($"/games/{PlayedAugustNinth}", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task ASupersededBoxscore_RedirectsWhateverCaseTheRouteWasAskedFor()
    {
        // The router matches /games/{id} case-insensitively, so anything stricter than it
        // lets a request round the redirect and be served the empty page it exists to stop
        // serving.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(AfterTheFork);

        var response = await site.GetWithoutRedirectsAsync($"/Games/{AbandonedAugustNinth}");

        Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
        Assert.Equal($"/games/{PlayedAugustNinth}", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task AnAliasPlayerId_RedirectsPermanentlyToHerCanonicalPage()
    {
        await using var site = await StartWithAliasIdsAsync(postgres);

        // Whatever case the route was asked for, for the box score redirect's reason: the
        // router matches /players/{id} case-insensitively, so a stricter match would serve
        // the alias a page of its own.
        foreach (var path in new[] { $"/players/{IbarraLosAngelesId}", $"/Players/{IbarraLosAngelesId}" })
        {
            var response = await site.GetWithoutRedirectsAsync(path);

            Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
            Assert.Equal($"/players/{IbarraNewYorkId}", response.Headers.Location?.ToString());
        }

        // …and the page it points at serves her, rather than being a redirect of its own.
        Assert.Equal(
            HttpStatusCode.OK,
            (await site.GetWithoutRedirectsAsync($"/players/{IbarraNewYorkId}")).StatusCode);
    }

    [Fact]
    public async Task AnAliasTeamId_RedirectsPermanentlyToTheClubsPage()
    {
        await using var site = await StartWithAliasIdsAsync(postgres);

        // Whatever case, for the player redirect's reason.
        foreach (var (alias, canonical) in new[]
        {
            ($"/teams/{SanFranciscoPostseasonId}", $"/teams/{SanFranciscoId}"),
            ($"/Teams/{SanFranciscoPostseasonId}", $"/teams/{SanFranciscoId}"),
            ($"/teams/{BostonPostseasonId}", $"/teams/{BostonId}"),
        })
        {
            var response = await site.GetWithoutRedirectsAsync(alias);

            Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
            Assert.Equal(canonical, response.Headers.Location?.ToString());
        }

        // …and the page it points at serves the club, rather than being a redirect of its own.
        Assert.Equal(
            HttpStatusCode.OK,
            (await site.GetWithoutRedirectsAsync($"/teams/{SanFranciscoId}")).StatusCode);
    }

    [Fact]
    public async Task NoPage_LinksAClubUnderItsAliasId()
    {
        // Every team link goes to the club's page, whichever of its rows the page holds:
        // the postseason game's schedule row and box score (whose structured data names
        // both clubs), and a woman whose only game is a postseason one, on her page
        // (memberOf) and in the players index.
        await using var site = await StartWithAliasIdsAsync(postgres);

        foreach (var path in new[] { "/", "/players", $"/games/{PostseasonGame}", $"/players/{GianelloniId}" })
        {
            var html = await site.GetPageAsync(path);

            Assert.DoesNotContain($"/teams/{SanFranciscoPostseasonId}", html);
            Assert.DoesNotContain($"/teams/{BostonPostseasonId}", html);
            Assert.Contains($"/teams/{SanFranciscoId}", html);
        }

        var row = GameRow(await site.GetHomePageAsync(), PostseasonGame);
        Assert.Contains($"href=\"/teams/{SanFranciscoId}\"", row);
        Assert.Contains($"href=\"/teams/{BostonId}\"", row);
    }

    [Fact]
    public async Task AnEntryWithNoClockAtAll_SupersedesNothingAndIsSupersededByNothing()
    {
        // `updated_at` is nullable, and a missing one is unreadable rather than old. Were it
        // treated as old, a replacement first served without one would be superseded by the
        // entry it replaced — the schedule losing the game and the redirect pointing
        // backwards, which is the worst direction to be wrong in.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(AfterTheFork);
        await site.ExecuteAsync(async db =>
        {
            var replacement = await db.Games.SingleAsync(g => g.ProviderId == PlayedAugustNinth);
            replacement.SourceUpdatedAt = null;
        });

        // A restart re-runs the resolution over the rows as they now stand. Re-ingesting the
        // snapshot would not: it would put the clock back from the payload first.
        await site.RestartAsync();

        var html = await site.WaitForPageAsync(
            "/", page => page.Contains($"data-game-id=\"{AbandonedAugustNinth}\""));
        Assert.Contains($"data-game-id=\"{PlayedAugustNinth}\"", html);
    }

    [Fact]
    public async Task ASurvivorsOwnBoxscore_StillServesItsContent()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(AfterTheFork);

        var response = await site.GetWithoutRedirectsAsync($"/games/{PlayedAugustNinth}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("In Progress", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TheSitemap_OffersOnlyBoxScoresWithContent()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(AugustThird);
        await site.IngestGamesIndexAsync(AfterTheFork);

        var xml = await site.GetPageAsync("/sitemap.xml");

        Assert.Contains($"/games/{PlayedAugustNinth}</loc>", xml);
        Assert.DoesNotContain($"/games/{AbandonedAugustNinth}</loc>", xml);
        Assert.Equal(30, Regex.Matches(xml, "<loc>[^<]*/games/").Count);
    }

    [Fact]
    public async Task TheSitemap_OffersAWomanAndAClubOnlyAtTheirCanonicalPages()
    {
        // The player and team halves of the rule above: an alias id answers with a
        // redirect, so listing it would spend crawl budget to be sent on to the page.
        await using var site = await StartWithAliasIdsAsync(postgres);

        var xml = await site.GetPageAsync("/sitemap.xml");

        Assert.Contains($"/players/{IbarraNewYorkId}</loc>", xml);
        Assert.DoesNotContain(IbarraLosAngelesId, xml);
        Assert.Equal(4, Regex.Matches(xml, "<loc>[^<]*/teams/").Count);
        Assert.Contains($"/teams/{SanFranciscoId}</loc>", xml);
        Assert.Contains($"/teams/{BostonId}</loc>", xml);
        Assert.DoesNotContain(SanFranciscoPostseasonId, xml);
        Assert.DoesNotContain(BostonPostseasonId, xml);

        // …and the club's one page is dated by both halves of its year: the postseason game
        // is the newest thing either of San Francisco's ids played.
        var postseason = await site.QueryAsync(db => db.Games.AsNoTracking()
            .SingleAsync(g => g.ProviderId == PostseasonGame));
        var newest = new[] { postseason.SourceUpdatedAt!.Value, postseason.BoxscoreUpdatedAt!.Value }.Max()
            .ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture);
        Assert.Contains(
            $"/teams/{SanFranciscoId}</loc><lastmod>{newest}</lastmod>",
            Regex.Replace(xml, @">\s+<", "><"));
    }

    [Fact]
    public async Task AClubTheSiteHoldsOnlyUnderItsAliasId_IsStillOfferedAtItsCanonicalPage()
    {
        // A site whose only games of a club are postseason ones — a fresh database started
        // in September, or a year whose playoffs schedule is out before anything else —
        // still renders the club's page at its canonical id, so the sitemap offers it there.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(PostseasonIndex);

        var xml = await site.GetPageAsync("/sitemap.xml");

        Assert.Equal(2, Regex.Matches(xml, "<loc>[^<]*/teams/").Count);
        Assert.Contains($"/teams/{SanFranciscoId}</loc>", xml);
        Assert.Contains($"/teams/{BostonId}</loc>", xml);
        Assert.Equal(
            HttpStatusCode.OK,
            (await site.GetWithoutRedirectsAsync($"/teams/{SanFranciscoId}")).StatusCode);
    }

    [Fact]
    public async Task TheLeaguesOwnRuling_OverridesTheFeedsClock()
    {
        // Authored so the two tiers disagree: the abandoned entry carries the newer
        // updated_at, so the feed's clock points at it, while the league's records name the
        // other one by stats_game_id. The league is stating a fact about the fixture where
        // the clock is a reading of ours, so it wins.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(TierOneDisagrees);

        var beforeTheRuling = await site.GetHomePageAsync();
        Assert.Contains($"data-game-id=\"{AbandonedAugustNinth}\"", beforeTheRuling);
        Assert.DoesNotContain($"data-game-id=\"{PlayedAugustNinth}\"", beforeTheRuling);

        await site.IngestLeagueRecordsAsync(Venues, Teams, ConfirmedGameRecords);

        var afterTheRuling = await site.GetHomePageAsync();
        Assert.Contains($"data-game-id=\"{PlayedAugustNinth}\"", afterTheRuling);
        Assert.DoesNotContain($"data-game-id=\"{AbandonedAugustNinth}\"", afterTheRuling);
    }

    [Fact]
    public async Task AnEntryTheFeedNoLongerSendsTeamIdsFor_IsResolvedFromItsStoredRow()
    {
        // The Aug 2 abandoned entry arrives from the provider with blank team ids now and is
        // skipped at parse (api-recon caveat 3), so its row holds the last good values and
        // nothing newer will ever reach it. Grouping has to read the row, not the payload.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(AugustThird);
        await site.IngestGamesIndexAsync(AfterTheFork);

        var html = await site.GetHomePageAsync();

        Assert.Contains("data-game-id=\"qk2oug9ikob2a1hl\"", html);
        Assert.DoesNotContain("data-game-id=\"gnja1cz7onrn3lmt\"", html);
    }

    [Fact]
    public async Task ATeamsOwnPage_ListsOnlyGamesThatExist()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(AugustThird);
        await site.IngestGamesIndexAsync(AfterTheFork);

        // New York, whose Aug 1, Aug 6, Aug 8 and Aug 9 fixtures all forked.
        var html = await site.GetPageAsync("/teams/fttth861nft1j2s7");

        Assert.Contains($"data-schedule-game-id=\"{PlayedAugustNinth}\"", html);
        Assert.DoesNotContain($"data-schedule-game-id=\"{AbandonedAugustNinth}\"", html);
        Assert.DoesNotContain($"data-schedule-game-id=\"{AbandonedAugustEighth}\"", html);
        Assert.DoesNotContain("data-schedule-game-id=\"mcns90grkf4vinwa\"", html);
        Assert.DoesNotContain("data-schedule-game-id=\"7e3ys466tbcontza\"", html);
    }

    [Fact]
    public async Task NoStatOnTheSite_ChangesBecauseAnEntryWasSuperseded()
    {
        // The experiment the acceptance criterion asks for, run both ways round the same
        // data: every surface that carries a number is captured with the resolution applied,
        // the mapping is then cleared behind the site's back, and the same surfaces are
        // captured again. The schedule moves; nothing that is a number does.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(AfterTheFork);
        await site.IngestBoxscoreAsync("boxscore-dmgjo870o24ty4q8-20260808T214749Z.json");
        await site.IngestBoxscoreAsync("boxscore-8m8qyyfytlcngh7s-20260809T020737Z.json");
        await site.IngestStandingsAsync("standings-c9sgab9f9yx00z75-20260809T021434Z.json");

        var resolved = await NumbersAsync(site);
        var resolvedSchedule = HtmlAssert.GameRowCount(await site.GetHomePageAsync());

        await site.ExecuteAsync(async db =>
        {
            foreach (var game in await db.Games.ToListAsync())
                game.SupersededByGameId = null;
        });

        Assert.Equal(resolved, await NumbersAsync(site));
        // …and the site really was in the other state for the second reading.
        Assert.NotEqual(resolvedSchedule, HtmlAssert.GameRowCount(await site.GetHomePageAsync()));
    }

    [Fact]
    public async Task AForkArrivingAfterDeploy_IsAbsorbedWithinOneIngestCycle()
    {
        // The whole production path — an object lands in the Archive and the job picks it up
        // — because the promise is that no new game id ever has to be added to a list by hand.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.ArchiveFixtureAsync("rest/games/20260809T013835Z.json", BeforeTheFork);
        await site.WaitForPageAsync("/", html => html.Contains($"data-game-id=\"{AbandonedAugustNinth}\""));

        await site.ArchiveFixtureAsync("rest/games/20260809T222506Z.json", AfterTheFork);

        var html = await site.WaitForPageAsync(
            "/", page => page.Contains($"data-game-id=\"{PlayedAugustNinth}\""));
        Assert.DoesNotContain($"data-game-id=\"{AbandonedAugustNinth}\"", html);
    }

    [Fact]
    public async Task AReplacementPastTheFirstPage_ResolvesWhenThatPageIsCapturedToo()
    {
        // What the truncated schedule poll cost a reader (api-recon caveat 48). These are the
        // two pages of one real poll: the Aug 30 fixture's abandoned entry is the last of the
        // provider's 50-entry default page and the game that was actually played is the first
        // of the page after it. For as long as capture asked for one page, the site had the
        // placeholder and not the game — so it served an empty box score for a fixture that
        // had been played and finished, and 404ed the page that held it.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.ArchiveFixtureAsync(FirstPageKey, TruncatedFirstPage);
        await site.WaitForIngestAsync(FirstPageKey);

        Assert.Equal(
            HttpStatusCode.OK,
            (await site.GetWithoutRedirectsAsync($"/games/{AbandonedAugustThirtieth}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await site.GetWithoutRedirectsAsync($"/games/{PlayedAugustThirtieth}")).StatusCode);

        // The second page of the same poll, ingested from its own key: nothing else changes,
        // and the placeholder stops being a game.
        await site.ArchiveFixtureAsync(TailPageKey, TailPage);
        await site.WaitForIngestAsync(TailPageKey);

        var response = await site.GetWithoutRedirectsAsync($"/games/{AbandonedAugustThirtieth}");
        Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
        Assert.Equal($"/games/{PlayedAugustThirtieth}", response.Headers.Location?.ToString());
        Assert.Equal(
            HttpStatusCode.OK,
            (await site.GetWithoutRedirectsAsync($"/games/{PlayedAugustThirtieth}")).StatusCode);
    }

    [Fact]
    public async Task ADeployAlone_PopulatesTheMapping_WithNoLedgerDelete()
    {
        // Replaying the ledger does not re-ingest a snapshot (issue #72), so a deploy that
        // adds a derived reading has to compute it on startup or the site sits without it
        // until the next snapshot happens to arrive.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(AfterTheFork);

        await site.ExecuteAsync(async db =>
        {
            foreach (var game in await db.Games.ToListAsync())
                game.SupersededByGameId = null;
        });
        Assert.Contains($"data-game-id=\"{AbandonedAugustNinth}\"", await site.GetHomePageAsync());

        await site.RestartAsync();

        var html = await site.WaitForPageAsync(
            "/", page => !page.Contains($"data-game-id=\"{AbandonedAugustNinth}\""));
        Assert.Contains($"data-game-id=\"{PlayedAugustNinth}\"", html);
    }

    [Fact]
    public async Task ARealGameBesideAnAbandonedEntry_GetsItsStadiumBeforeItGoesFinal()
    {
        // The ride-along (api-recon caveat 2): the league's record for this fixture carries no
        // stats_game_id yet, so it joins on its date and its two teams — and the abandoned
        // twin used to sit in that candidate set, making the match ambiguous and costing the
        // real game its stadium and ticket line for the hours until finality.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(AfterTheFork);
        await site.IngestLeagueRecordsAsync(Venues, Teams, PendingGameRecords);

        var html = await site.GetPageAsync($"/games/{PlayedAugustEighth}");

        Assert.Contains("Robin Roberts Stadium", html);
    }

    /// <summary>
    /// Ibarra under both her ids, and San Francisco and Boston under both theirs: the regular
    /// season, then the postseason game, in the order the archive replays them.
    /// </summary>
    private static async Task<SiteHarness> StartWithAliasIdsAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(WholeSeasonFirstPage);
        foreach (var boxscore in IbarraUnderBothIds)
            await site.IngestBoxscoreAsync(boxscore);
        await site.IngestGamesIndexAsync(PostseasonIndex);
        await site.IngestBoxscoreAsync(PostseasonBoxscore);
        return site;
    }

    private static string GameRow(string html, string gameId) =>
        HtmlAssert.TableRow(html, "data-game-id", gameId);

    /// <summary>
    /// Every surface on the site that carries a number this feature is not allowed to move:
    /// the league's standings table, both leaderboards, and a team's own stat tables and
    /// completed-game count.
    /// </summary>
    private static async Task<IReadOnlyList<string>> NumbersAsync(SiteHarness site)
    {
        var home = await site.GetHomePageAsync();
        var team = await site.GetPageAsync("/teams/fttth861nft1j2s7");
        var teamGames = await site.QueryAsync(db => TeamGames.CountAsync(db, GamePhase.RegularSeason));
        return
        [
            string.Join(",", teamGames.OrderBy(count => count.Key).Select(count => $"{count.Key}={count.Value}")),
            HtmlAssert.Table(home, "data-standings"),
            HtmlAssert.Table(await site.GetPageAsync("/leaders/batting"), "data-leaderboard", "batting"),
            HtmlAssert.Table(await site.GetPageAsync("/leaders/pitching"), "data-leaderboard", "pitching"),
            HtmlAssert.Table(team, "data-team-batting"),
            HtmlAssert.Table(team, "data-team-pitching"),
        ];
    }
}
