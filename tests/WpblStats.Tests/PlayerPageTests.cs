using System.Net;
using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class PlayerPageTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string SfBosGameId = "qk2oug9ikob2a1hl";

    private const string GianelloniId = "v3d0akr1chosb9hc";
    private const string WhitmoreId = "5htcb87cbshse09e";

    /// <summary>
    /// Samantha Gutierrez, a substitute in the SF@BOS final: an official batting line of
    /// explicit zeros, no plate appearance in any play, and so no line of ours beside it.
    /// She did take the field at third, which since #127 is a table rather than a sentence.
    /// </summary>
    private const string GutierrezId = "0unpm1ekzapebqws";

    /// <summary>
    /// Joely Leguizamon, the SF shortstop: three putouts, two assists and two errors, the
    /// only line in this final that does not field a perfect 1.000.
    /// </summary>
    private const string LeguizamonId = "nkyvasxbczf0o2br";

    /// <summary>
    /// Beth Greenwood, the BOS catcher: three bases stolen with her behind the plate, and
    /// the reason the fielding table names them SBA rather than reusing batting's SB.
    /// </summary>
    private const string GreenwoodId = "ivkfx1lpe1vhbuq0";

    /// <summary>
    /// The same final with Gutierrez's <c>hitting</c> <em>and</em> <c>fielding</c> blocks
    /// removed, so she is on the card and on no stat line at all. The provider does
    /// publish players this way — the four unidentified names in this very boxscore carry
    /// no block either — and it is the one state the page can say nothing more about than
    /// that there is nothing yet. The fielding block went with the hitting one when #127
    /// taught the parser to read it: a player carrying one is on a line the site holds,
    /// which is precisely what this fixture exists to be the absence of.
    /// </summary>
    private const string CardedWithoutALineBoxscore = "boxscore-carded-without-a-line.json";

    /// <summary>
    /// Paloma Benach, whose league record names none of her ids, so neither of them is her
    /// page by the record's say (#227): her regular-season id, and the one the feed minted
    /// her for the postseason — which sorts first by ordinal, so only the date decides.
    /// </summary>
    private const string BenachRegularSeasonId = "ow19tkcctx9fd643";

    private const string BenachPostseasonId = "gwnsxjnoq1owclex";

    [Fact]
    public async Task AWomanNoRecordNamesAnIdOf_HasHerPageAtHerEarliestId()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync("games-index-20260904T003617Z-000000.json");
        await site.IngestGamesIndexAsync("games-index-5x0sxr7m1ntzd1z4-20260919T235354Z.json");

        // September first, so the id the site saw first is the postseason one: what decides
        // is which id played first, not which arrived first. Series A game 1 in Boston, then
        // BOS at SF on 08-15, both started by Benach.
        await site.IngestBoxscoreAsync("boxscore-5x0sxr7m1ntzd1z4-20260914T200058Z.json");
        await site.IngestBoxscoreAsync("boxscore-20f8lv4g5kfttfg1-20260816T021756Z.json");

        // Without following redirects, so the URL that answers is the page itself: her
        // regular-season id serves her, and the postseason id points at it.
        var page = await site.GetWithoutRedirectsAsync($"/players/{BenachRegularSeasonId}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var alias = await site.GetWithoutRedirectsAsync($"/players/{BenachPostseasonId}");
        Assert.Equal(HttpStatusCode.MovedPermanently, alias.StatusCode);
        Assert.Equal($"/players/{BenachRegularSeasonId}", alias.Headers.Location?.ToString());

        // Her postseason line, played under the other id, totalled on this page. By hand
        // from the box score: 2.0 IP, 6 H, 5 R, all earned, 2 BB, 1 SO.
        // G IP H R ER BB SO ERA WHIP.
        var html = await page.Content.ReadAsStringAsync();
        Assert.Equal(
            ["1", "2.0", "6", "5", "5", "2", "1", "22.50", "4.00"],
            Assert.Single(BodyRows(HtmlAssert.Table(html, "data-postseason-pitching"))));
        Assert.DoesNotContain(BenachPostseasonId, html);
    }

    /// <summary>
    /// Diana Ibarra, who went from New York to Los Angeles mid-season and was minted a new
    /// id by the feed for it (#227). Her league record names the New York one, so that is
    /// her page; the Los Angeles id is on no URL of its own.
    /// </summary>
    private const string IbarraNewYorkId = "moizfkn9dtrm4vno";

    /// <summary>
    /// Maika Dumais, whose record names her regular-season id; the feed minted her another
    /// for the postseason, and she pitched Series A game 1 under it.
    /// </summary>
    private const string DumaisId = "lx8fhakk17z85naw";

    [Fact]
    public async Task ATradedWomansPage_HasEveryGameOfBothHerIds_InARowPerClubOverHerCombinedLine()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync("games-index-20260904T003617Z-000000.json");
        await site.IngestBoxscoreAsync("boxscore-8alsgvzc90ypwphl-20260803T164856Z.json");
        await site.IngestBoxscoreAsync("boxscore-awbrugq1q63c3uph-20260903T011806Z.json");
        // And her September: Los Angeles at New York in the postseason, which the feed
        // played under a third id of hers and a second id of each club (caveats 53, 55).
        await site.IngestGamesIndexAsync("games-index-j4uofrn55sr4wnlt-20260919T235354Z.json");
        await site.IngestBoxscoreAsync("boxscore-j4uofrn55sr4wnlt-20260912T205241Z.json");

        var html = await site.GetPageAsync($"/players/{IbarraNewYorkId}");

        // The number she wears now, from her latest box score — 6 for Los Angeles, not the
        // 8 she wore under this page's own id — which is the number /players gives her.
        Assert.Contains("#6 · Bats R · Throws R · Los Angeles Queens", WebUtility.HtmlDecode(html));

        // Both games in the one regular-season log: 08-02 for New York under this id, and
        // 08-21 for Los Angeles under the one the feed minted her after the move.
        HtmlAssert.TableRow(html, "data-log-game-id", "8alsgvzc90ypwphl");
        HtmlAssert.TableRow(html, "data-log-game-id", "awbrugq1q63c3uph");

        // By hand from the two box scores. New York: 1 for 2. Los Angeles: a walk in her
        // only plate appearance, so no at-bat to put an average or a slugging figure over.
        // Together: 3 PA, 2 AB, 1 H, 1 BB — .500 / .667 / .500 / 1.167, which is the line
        // the leaderboard ranks her on.
        // Club G PA AB R H 2B 3B HR RBI BB SO SB CS AVG OBP SLG OPS.
        var batting = BodyRows(HtmlAssert.Table(html, "data-season-batting"));
        Assert.Equal(3, batting.Count);
        Assert.Equal(
            ["New York Heights", "1", "2", "2", "0", "1", "0", "0", "0", "0", "0", "0", "0", "0", ".500", ".500", ".500", "1.000"],
            batting[0]);
        Assert.Equal(
            ["Los Angeles Queens", "1", "1", "0", "0", "0", "0", "0", "0", "0", "1", "0", "0", "0", "—", "1.000", "—", "—"],
            batting[1]);
        Assert.Equal(
            ["Total", "2", "3", "2", "0", "1", "0", "0", "0", "0", "1", "0", "0", "0", ".500", ".667", ".500", "1.167"],
            batting[2]);

        // One putout in left for New York, one in centre for Los Angeles.
        // Club Pos G TC PO A E DP FLD% SBA CSB PB.
        var fielding = BodyRows(HtmlAssert.Table(html, "data-season-fielding"));
        Assert.Equal(3, fielding.Count);
        Assert.Equal(["New York Heights", "LF", "1", "1", "1", "0", "0", "0", "1.000", "0", "0", "0"], fielding[0]);
        Assert.Equal(["Los Angeles Queens", "CF", "1", "1", "1", "0", "0", "0", "1.000", "0", "0", "0"], fielding[1]);
        Assert.Equal(["Total", "LF/CF", "2", "2", "2", "0", "0", "0", "1.000", "0", "0", "0"], fielding[2]);

        // Her postseason is one club's, so one line and no row per club: a walk and a run
        // in her one trip to the plate. G PA AB R H 2B 3B HR RBI BB SO SB CS AVG OBP SLG OPS.
        Assert.Equal(
            ["1", "1", "0", "1", "0", "0", "0", "0", "0", "1", "0", "0", "0", "—", "1.000", "—", "—"],
            Assert.Single(BodyRows(HtmlAssert.Table(html, "data-postseason-batting"))));
    }

    [Fact]
    public async Task AWomansPostseasonId_IsHerPostseasonSection_AndNoPartOfHerSeason()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestGamesIndexAsync("games-index-5x0sxr7m1ntzd1z4-20260919T235354Z.json");
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        await site.IngestBoxscoreAsync("boxscore-5x0sxr7m1ntzd1z4-20260914T200058Z.json");

        var html = await site.GetPageAsync($"/players/{DumaisId}");

        HtmlAssert.TableRow(html, "data-postseason-log-game-id", "5x0sxr7m1ntzd1z4");
        HtmlAssert.TableRow(html, "data-log-game-id", SfBosGameId);
        Assert.DoesNotContain("data-log-game-id=\"5x0sxr7m1ntzd1z4\"", html);

        // One club in each phase, so each table is the one line it always was. Her season:
        // the 2.1 innings of 08-02 and not the 3.1 they would be with September in them.
        // Her postseason, by hand: one inning, no hit, no walk, one strikeout.
        // G IP H R ER BB SO ERA WHIP.
        var season = BodyRows(HtmlAssert.Table(html, "data-season-pitching"));
        Assert.Equal(["1", "2.1"], Assert.Single(season).Take(2));
        Assert.Equal(
            ["1", "1.0", "0", "0", "0", "0", "1", "0.00", "0.00"],
            Assert.Single(BodyRows(HtmlAssert.Table(html, "data-postseason-pitching"))));
    }

    /// <summary>The decoded cells of each body row of <paramref name="table"/>, top to bottom.</summary>
    private static List<IReadOnlyList<string>> BodyRows(string table) =>
        Regex
            .Matches(table, "<tbody.*?</tbody>", RegexOptions.Singleline)
            .SelectMany(body => Regex.Matches(
                body.Value, "<tr.*?</tr>", RegexOptions.Singleline))
            .Select(row => HtmlAssert.Cells(row.Value))
            .ToList();

    private static async Task<SiteHarness> StartWithFinalAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        return site;
    }

    [Fact]
    public async Task PlayerPage_ShowsBioSeasonLineAndGameLog()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/players/{GianelloniId}");

        Assert.Contains("<h1>Amanda Gianelloni</h1>", html);
        Assert.Contains("#5 · Bats R · Throws R · San Francisco Firebells", WebUtility.HtmlDecode(html));

        // Season line: G PA AB R H 2B 3B HR RBI BB SO SB CS AVG OBP SLG OPS — the same
        // values the leaderboard shows.
        var seasonTable = HtmlAssert.Table(html, "data-season-batting");
        Assert.Equal(
            ["1", "5", "5", "1", "3", "0", "0", "0", "3", "0", "1", "1", "0", ".600", ".600", ".600", "1.200"],
            HtmlAssert.Cells(seasonTable));

        // One game-log row, linking to that game's box score.
        var logRow = HtmlAssert.TableRow(html, "data-log-game-id", SfBosGameId);
        Assert.Contains($"href=\"/games/{SfBosGameId}\"", logRow);
        Assert.Equal(
            ["2026-08-02 11:30 PM UTC", "at Boston Hunters", "5", "1", "3", "0", "0", "0", "3", "0", "1", "1"],
            HtmlAssert.Cells(logRow));
    }

    [Fact]
    public async Task TwoWayPlayer_ShowsBattingAndPitchingSections()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/players/{WhitmoreId}");

        // Whitmore batted second and started the game on the mound.
        Assert.Contains("data-season-batting", html);
        Assert.Equal(
            ["1", "3.0", "1", "1", "0", "2", "1", "0.00", "1.00"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-season-pitching")));
        Assert.Contains("data-pitching-log", html);
    }

    /// <summary>
    /// The fielding half of a player page (#127): a season line and a game log, from the
    /// official box score rather than from anything the site derived. Gianelloni turned
    /// four assists at second and touched nothing else, so her chances are all assists and
    /// she fields a clean 1.000.
    /// </summary>
    [Fact]
    public async Task PlayerPage_ShowsSeasonFieldingAndAFieldingGameLog()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/players/{GianelloniId}");

        // Pos G TC PO A E DP FLD% SBA CSB PB
        Assert.Equal(
            ["2B", "1", "4", "0", "4", "0", "0", "1.000", "0", "0", "0"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-season-fielding")));

        // Date Opponent Pos TC PO A E DP
        Assert.Equal(
            ["2026-08-02 11:30 PM UTC", "at Boston Hunters", "2B", "4", "0", "4", "0", "0"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-fielding-log")));

        // The legend entry that keeps the fielding SBA from being read as batting's SB.
        Assert.Contains("Stolen bases allowed while she was in the battery", html);
    }

    /// <summary>
    /// An error costs the percentage, and an empty chance column does not. Leguizamon's
    /// 3 PO + 2 A over 7 chances is .714 — the one line in this final that is not perfect,
    /// and the check that the denominator counts errors rather than dropping them.
    /// </summary>
    [Fact]
    public async Task FieldingPercentage_CountsErrorsInTheDenominator()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/players/{LeguizamonId}");

        Assert.Equal(
            ["SS", "1", "7", "3", "2", "2", "0", ".714", "0", "0", "0"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-season-fielding")));
    }

    /// <summary>
    /// The catcher's columns, which are the only reason SBA/CSB/PB are on the table at
    /// all. Greenwood was behind the plate for three steals; her batting SB on the same
    /// page is a different number about a different thing, which is why they are not
    /// spelled the same.
    /// </summary>
    [Fact]
    public async Task ACatchersFieldingLine_CarriesTheBasesStolenOnHer()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/players/{GreenwoodId}");

        Assert.Equal(
            ["C", "1", "4", "4", "0", "0", "0", "1.000", "3", "0", "0"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-season-fielding")));
    }

    [Fact]
    public async Task LeaderboardAndBoxscore_LinkToPlayerPages()
    {
        await using var site = await StartWithFinalAsync(postgres);

        Assert.Contains($"href=\"/players/{GianelloniId}\"",
            await site.GetPageAsync("/leaders/batting"));
        Assert.Contains($"href=\"/players/{WhitmoreId}\"",
            await site.GetPageAsync("/leaders/pitching"));
        Assert.Contains($"href=\"/players/{GianelloniId}\"",
            await site.GetPageAsync($"/games/{SfBosGameId}"));
    }

    [Fact]
    public async Task UnknownPlayer_Is404()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var response = await site.GetAsync("/players/nobody");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>
    /// What #83's sentence about the field was standing in for, now that the page can show
    /// it (#127). She appeared, the box score says she did nothing at the plate, and she
    /// played third — so instead of being told she fielded, she is shown her fielding: one
    /// game at 3B with no chance at all, and a fielding percentage of "—" rather than a
    /// flattering 1.000 over an empty denominator.
    /// </summary>
    [Fact]
    public async Task APlayerWhoOnlyTookTheField_IsShownHerFieldingRatherThanToldAboutIt()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/players/{GutierrezId}");

        Assert.DoesNotContain("data-player-no-stats", html);
        Assert.DoesNotContain("she has appeared only in the field", html);
        Assert.DoesNotContain("-withheld", html);
        Assert.DoesNotContain("data-season-batting", html);

        // Pos G TC PO A E DP FLD% SBA CSB PB
        Assert.Equal(
            ["3B", "1", "0", "0", "0", "0", "0", "—", "0", "0", "0"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-season-fielding")));
    }

    /// <summary>
    /// And the case the same sentence was never true of: a player on the card and on no
    /// stat line at all. There is no fielding to point at and no game to reconcile, so
    /// the page says the one thing it knows.
    /// </summary>
    [Fact]
    public async Task APlayerOnNoStatLineAtAll_IsToldOnlyThatThereIsNothingYet()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(CardedWithoutALineBoxscore);

        var html = await site.GetPageAsync($"/players/{GutierrezId}");

        Assert.Contains("data-player-no-stats=\"none\"", html);
        Assert.DoesNotContain("appeared only in the field", html);
        Assert.DoesNotContain("await reconciliation", html);
        Assert.DoesNotContain("-withheld", html);
        Assert.DoesNotContain("data-season-fielding", html);

        // The game still reconciles — an all-zero line is worth nothing to a team total —
        // so this is a page with nothing on it rather than one with something held back,
        // which is the only reason the two sentences differ.
        Assert.Contains("data-season-batting", await site.GetPageAsync($"/players/{GianelloniId}"));
    }
}
