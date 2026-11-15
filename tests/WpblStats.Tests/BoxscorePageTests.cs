using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class BoxscorePageTests(PostgresFixture postgres)
{
    // Real archived snapshot of GET /v1/games taken after game qk2oug9ikob2a1hl went final.
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";

    // Real archived snapshots of GET /v1/games/qk2oug9ikob2a1hl/boxscore: mid-game
    // (top of the 3rd) and after the game went final (11-3 away win).
    private const string GameId = "qk2oug9ikob2a1hl";
    private const string EarlyBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T004813Z.json";
    private const string FinalBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    private const string AwayTeamId = "vhubhz8li07tmgq8"; // San Francisco Firebells
    private const string HomeTeamId = "9f08or2mffx81409"; // Boston Hunters

    // LA@NY the same night, the one archived final in the fixtures with a home run in it.
    private const string HomeRunGameId = "8alsgvzc90ypwphl";
    private const string HomeRunBoxscore = "boxscore-8alsgvzc90ypwphl-20260803T164856Z.json";

    // Real archived GET /v1/games taken 2026-08-14, by when all three of the games the
    // linescore-shape tests below use had gone final.
    private const string LateGamesSnapshot = "games-index-20260814T161403Z.json";

    // BOS@NY 2026-08-13, won 6-1 in seven. On the final out the provider rolled its clock
    // into an 8th inning nobody batted and grew line[] to match (api-recon caveat 39).
    private const string RolledClockGameId = "oxmfgfm084vlisfi";
    private const string RolledClockBoxscore = "boxscore-oxmfgfm084vlisfi-20260814T024123Z.json";
    private const string RolledClockAwayTeamId = "9f08or2mffx81409"; // Boston Hunters
    private const string RolledClockHomeTeamId = "fttth861nft1j2s7"; // New York Heights

    // SF@LA 2026-08-07, won 12-3 by the home side, which therefore never came out for the
    // bottom of the 7th — and has a 0 in line[] for it anyway.
    private const string HomeWinGameId = "qik38y6p8336rqzc";
    private const string HomeWinBoxscore = "boxscore-qik38y6p8336rqzc-20260810T132354Z.json";
    private const string HomeWinAwayTeamId = "vhubhz8li07tmgq8"; // San Francisco Firebells
    private const string HomeWinHomeTeamId = "v4gisr4rbgmn67b0"; // Los Angeles Queens

    // NY@BOS 2026-08-09, the one archived game that genuinely went past seven.
    private const string ExtraInningsGameId = "uqnlzivjhyjg4cj9";
    private const string ExtraInningsBoxscore = "boxscore-uqnlzivjhyjg4cj9-20260810T132354Z.json";
    private const string ExtraInningsAwayTeamId = "fttth861nft1j2s7"; // New York Heights
    private const string ExtraInningsHomeTeamId = "9f08or2mffx81409"; // Boston Hunters

    [Fact]
    public async Task BoxscorePage_ShowsTheLinescore()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync($"/games/{GameId}");

        // Team, runs per inning, then R/H/E totals.
        Assert.Equal(
            ["San Francisco Firebells", "1", "2", "7", "0", "0", "1", "0", "11", "15", "3"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-linescore-team-id", AwayTeamId)));
        Assert.Equal(
            ["Boston Hunters", "0", "1", "0", "2", "0", "0", "0", "3", "2", "0"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-linescore-team-id", HomeTeamId)));
    }

    [Fact]
    public async Task Linescore_LeavesOutTheInningTheProviderRolledIntoOnTheFinalOut()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(LateGamesSnapshot);
        await site.IngestBoxscoreAsync(RolledClockBoxscore);

        var html = await site.GetPageAsync($"/games/{RolledClockGameId}");

        // Seven columns and no eighth: the game's last play is in the bottom of the 7th
        // and both staffs are charged 7.0 innings, so the 8th the provider appended to
        // line[] as it went final is a clock reading, not an inning (caveat 39).
        Assert.Equal(
            ["Boston Hunters", "2", "0", "0", "1", "3", "0", "0", "6", "11", "0"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-linescore-team-id", RolledClockAwayTeamId)));
        Assert.Equal(
            ["New York Heights", "0", "0", "0", "1", "0", "0", "0", "1", "8", "2"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-linescore-team-id", RolledClockHomeTeamId)));
    }

    [Fact]
    public async Task Linescore_LeavesTheBottomHalfEmptyWhenTheHomeTeamNeverBatted()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(LateGamesSnapshot);
        await site.IngestBoxscoreAsync(HomeWinBoxscore);

        var html = await site.GetPageAsync($"/games/{HomeWinGameId}");

        // LA led 12-3 after the top of the 7th, so there was no bottom of the 7th to
        // play. The provider files a 0 for it; a 0 claims three outs were made, and the
        // cell is left blank instead — the last column keeps its number for SF, who did
        // bat, and the two rows still line up.
        Assert.Equal(
            ["San Francisco Firebells", "0", "0", "1", "0", "0", "2", "0", "3", "7", "2"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-linescore-team-id", HomeWinAwayTeamId)));
        Assert.Equal(
            ["Los Angeles Queens", "0", "3", "4", "1", "1", "3", "", "12", "13", "1"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-linescore-team-id", HomeWinHomeTeamId)));
    }

    [Fact]
    public async Task Linescore_KeepsAnEighthInningThatWasActuallyBatted()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(LateGamesSnapshot);
        await site.IngestBoxscoreAsync(ExtraInningsBoxscore);

        var html = await site.GetPageAsync($"/games/{ExtraInningsGameId}");

        // The other side of the same trim, and why it cannot key on the score alone: this
        // game is labelled "Final - 8 innings" exactly like the rolled-clock one above,
        // and here the 8th is real — both clubs batted it and both scored.
        Assert.Equal(
            ["New York Heights", "1", "0", "2", "2", "0", "0", "0", "2", "7", "12", "4"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-linescore-team-id", ExtraInningsAwayTeamId)));
        Assert.Equal(
            ["Boston Hunters", "1", "0", "0", "1", "3", "0", "0", "1", "6", "9", "3"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-linescore-team-id", ExtraInningsHomeTeamId)));
    }

    [Fact]
    public async Task Boxscore_SaysFinalAndLetsTheLinescoreSayHowLong()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(LateGamesSnapshot);
        await site.IngestBoxscoreAsync(RolledClockBoxscore);
        await site.IngestBoxscoreAsync(ExtraInningsBoxscore);

        // Both arrive from the provider as "Final - 8 innings" and neither repeats it. On
        // the rolled-clock game the count is simply false; on the extra-inning one it is
        // true and still redundant, because the linescore beside it is eight columns wide
        // and can be checked against the plays under it (issue #145).
        var rolled = Scoreboard(await site.GetPageAsync($"/games/{RolledClockGameId}"));
        Assert.Contains("Final", rolled);
        Assert.DoesNotContain("innings", rolled);

        var extras = Scoreboard(await site.GetPageAsync($"/games/{ExtraInningsGameId}"));
        Assert.Contains("Final", extras);
        Assert.DoesNotContain("innings", extras);
    }

    [Fact]
    public async Task Linescore_MidGame_LeavesTheHalfStillToBeBattedEmpty()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(EarlyBoxscore);

        var html = await site.GetPageAsync($"/games/{GameId}");

        // Snapshot taken in the top of the 3rd: SF are batting it, Boston have not come
        // out for the bottom yet. The provider opens the inning with a 0 on both lines,
        // and the one that has not been played reads as a scoreless inning already in the
        // book — the same padding as the rolled clock, one inning short of final.
        Assert.Equal(
            ["San Francisco Firebells", "1", "2", "6", "9", "9", "1"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-linescore-team-id", AwayTeamId)));
        Assert.Equal(
            ["Boston Hunters", "0", "1", "", "1", "0", "0"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-linescore-team-id", HomeTeamId)));
    }

    [Fact]
    public async Task BoxscorePage_LeadsWithTheScore()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync($"/games/{GameId}");

        // The one fact a reader opens a box score for, said before the linescore that
        // holds it in an R column: both clubs, both totals, and where the game got to.
        var scoreboard = Scoreboard(html);
        Assert.Equal(["11", "San Francisco Firebells"], ScoreboardTeam(scoreboard, AwayTeamId));
        Assert.Equal(["3", "Boston Hunters"], ScoreboardTeam(scoreboard, HomeTeamId));
        Assert.Contains("Final", scoreboard);

        // Above the linescore, which is what makes it the page's headline.
        Assert.True(
            html.IndexOf("data-scoreboard", StringComparison.Ordinal)
                < html.IndexOf("data-linescore-team-id", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Scoreboard_PlatesEachMarkInTheClubsPublishedColour()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);
        await site.IngestLeagueRecordsAsync(
            "wp-venues-20260807T212528Z.json",
            "wp-teams-20260807T212528Z.json",
            "wp-games-20260807T212528Z.json");

        var html = await site.GetPageAsync($"/games/{GameId}");
        var scoreboard = Scoreboard(html);

        // Each side's plate takes the club's own published primary (api-recon caveat 35),
        // inline as data — SF aubergine, Boston green — and carries the club's mark.
        Assert.Contains("--team-plate: #2c1747", scoreboard);
        Assert.Contains("--team-plate: #00281e", scoreboard);
        Assert.Contains($"data-team-crest=\"{AwayTeamId}\"", scoreboard);
        Assert.Contains($"data-team-crest=\"{HomeTeamId}\"", scoreboard);
    }

    [Fact]
    public async Task Scoreboard_WithoutTeamRecords_LeavesThePlateToTheSharedFallback()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync($"/games/{GameId}");

        // No league record means no colour and no logo: the style attribute is omitted
        // entirely (the stylesheet's fallback takes over) rather than emitted empty.
        Assert.DoesNotContain("--team-plate", Scoreboard(html));
    }

    [Fact]
    public async Task BoxscorePage_ShowsBothTeamsBattingTables()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync($"/games/{GameId}");

        // Player, position, AB, R, H, 2B, 3B, HR, RBI, BB, HBP, SO, SB, CS, SF, SH, GIDP.
        // Presto omitted Gianelloni's zero 'bb' key and Blunt's zero 'so' key; both
        // render as 0, as does every category neither of them recorded.
        Assert.Equal(
            ["Amanda Gianelloni", "2B", "5", "1", "3", "0", "0", "0", "3", "0", "0", "1", "1", "0", "0", "0", "0"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-batting-player-id", "v3d0akr1chosb9hc")));
        Assert.Equal(
            ["Kate Blunt", "2B", "3", "0", "0", "0", "0", "0", "0", "1", "0", "0", "0", "0", "0", "0", "0"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-batting-player-id", "6yezcikkcsqlcbk4")));

        // The categories the page used to drop on the floor: Albayati's double, Leblanc's
        // hit by pitch, and Whitmore's sacrifice fly and double play.
        Assert.Equal(
            ["Jill Albayati", "LF/P", "5", "1", "1", "1", "0", "0", "0", "0", "0", "2", "0", "0", "0", "0", "0"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-batting-player-id", "bpyqct4a85lh306g")));
        Assert.Equal(
            ["Andreanne Leblanc", "1B", "2", "1", "1", "0", "0", "0", "1", "2", "1", "0", "0", "0", "0", "0", "0"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-batting-player-id", "19hks0fi4jxlzunj")));
        Assert.Equal(
            ["Kelsie Whitmore", "P/CF", "3", "0", "0", "0", "0", "0", "1", "1", "0", "0", "0", "0", "1", "0", "1"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-batting-player-id", "5htcb87cbshse09e")));

        // Each team's table lists its batters in lineup order, leadoff hitter first.
        var awayBatters = PlayerIds(Table(html, "batting", AwayTeamId), "batting");
        var homeBatters = PlayerIds(Table(html, "batting", HomeTeamId), "batting");
        Assert.Equal(12, awayBatters.Count);
        Assert.Equal(14, homeBatters.Count);
        Assert.Equal("v3d0akr1chosb9hc", awayBatters[0]); // Gianelloni, batting 1st
        Assert.Equal("6yezcikkcsqlcbk4", homeBatters[0]); // Blunt, batting 1st
    }

    /// <summary>
    /// A line keeps the id the feed recorded it under, and its link goes to the woman's
    /// page (#227). Diana Ibarra led off for Los Angeles on 08-21 under the id the feed
    /// minted her at the trade; her page is the New York id her league record names, and
    /// the Los Angeles one only redirects there.
    /// </summary>
    [Fact]
    public async Task ALineUnderAnAliasId_LinksToHerCanonicalPage()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync("games-index-20260904T003617Z-000000.json");
        await site.IngestBoxscoreAsync(HomeRunBoxscore);
        await site.IngestBoxscoreAsync("boxscore-awbrugq1q63c3uph-20260903T011806Z.json");

        var html = await site.GetPageAsync("/games/awbrugq1q63c3uph");

        var ibarra = HtmlAssert.TableRow(html, "data-batting-player-id", "27svefz41ds4k58k");
        Assert.Contains("href=\"/players/moizfkn9dtrm4vno\"", ibarra);
    }

    [Fact]
    public async Task BoxscorePage_CapitalizesPositions()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync($"/games/{GameId}");

        // The feed sends positions lowercase and they are stored that way; the page reads
        // them as a scorecard prints them, slash and all.
        Assert.Equal(
            "2B",
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-batting-player-id", "v3d0akr1chosb9hc"))[1]);
        Assert.Equal(
            "P/CF",
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-batting-player-id", "5htcb87cbshse09e"))[1]);
    }

    [Fact]
    public async Task BoxscorePage_ShowsBothTeamsPitchingTables()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync($"/games/{GameId}");

        // Player, IP, H, R, ER, BB, SO, HR.
        Assert.Equal(
            ["Kelsie Whitmore", "3.0", "1", "1", "0", "2", "1", "0"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-pitching-player-id", "5htcb87cbshse09e")));
        Assert.Equal(
            ["Raine Padgham", "2.2", "9", "10", "10", "3", "3", "0"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-pitching-player-id", "0bmjr7fj9cu71yvt")));

        // Albayati pitched two perfect innings, so Presto omitted her zero 'h', 'r',
        // 'er', and 'bb' keys entirely; all render as 0.
        Assert.Equal(
            ["Jill Albayati", "2.0", "0", "0", "0", "0", "1", "0"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-pitching-player-id", "bpyqct4a85lh306g")));

        // Pitchers appear in the order they entered the game.
        Assert.Equal(
            ["5htcb87cbshse09e", "wqe4emzjph7jjxbe", "bpyqct4a85lh306g"], // Whitmore, Eckert, Albayati
            PlayerIds(Table(html, "pitching", AwayTeamId), "pitching"));
    }

    [Fact]
    public async Task BoxscorePage_ShowsHomeRuns_InBothFamilies()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(HomeRunBoxscore);

        var html = await site.GetPageAsync($"/games/{HomeRunGameId}");

        // Nobody homered in SF@BOS, so the column above proves only that it renders.
        // Benites' four-hit night included one, and Fox is the pitcher who gave it up.
        Assert.Equal(
            ["Denae Benites", "C", "4", "3", "4", "0", "0", "1", "2", "0", "0", "0", "1", "0", "0", "0", "0"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-batting-player-id", "6fn9036v8jpxmptb")));
        Assert.Equal(
            ["Maggie Fox", "2.0", "1", "1", "1", "1", "2", "1"],
            HtmlAssert.Cells(HtmlAssert.TableRow(html, "data-pitching-player-id", "v4hgumauqrlhu8cl")));
    }

    [Fact]
    public async Task BoxscoreIngest_StoresThePitchingStatsTheTableDoesNotShow()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        // Batters faced and hit batters are on the line but not in the pitching table, so
        // the stored row is the only place they can be read back from. They are kept
        // because the provider sends them and a column is cheaper to add than a season of
        // snapshots is to replay.
        var padgham = await site.QueryAsync(db => db.PitchingLines
            .SingleAsync(l => l.Player!.ProviderId == "0bmjr7fj9cu71yvt" && l.Game!.ProviderId == GameId));

        Assert.Equal(22, padgham.BattersFaced);
        Assert.Equal(2, padgham.HitByPitch);
    }

    [Fact]
    public async Task IngestingSameBoxscoreTwice_YieldsIdenticalPage()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        await site.IngestBoxscoreAsync(FinalBoxscore);
        var first = await site.GetPageAsync($"/games/{GameId}");

        await site.IngestBoxscoreAsync(FinalBoxscore);
        var second = await site.GetPageAsync($"/games/{GameId}");

        Assert.Equal(first, second);
    }

    [Fact]
    public async Task NewerBoxscore_UpdatesLinesInPlace()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        // Mid-game snapshot: three innings played, 9-1.
        await site.IngestBoxscoreAsync(EarlyBoxscore);
        var midGame = await site.GetPageAsync($"/games/{GameId}");
        Assert.Equal(
            ["San Francisco Firebells", "1", "2", "6", "9", "9", "1"],
            HtmlAssert.Cells(HtmlAssert.TableRow(midGame, "data-linescore-team-id", AwayTeamId)));

        await site.IngestBoxscoreAsync(FinalBoxscore);
        var final = await site.GetPageAsync($"/games/{GameId}");

        // The newer snapshot replaced the linescore and lines rather than adding rows.
        Assert.Equal(
            ["San Francisco Firebells", "1", "2", "7", "0", "0", "1", "0", "11", "15", "3"],
            HtmlAssert.Cells(HtmlAssert.TableRow(final, "data-linescore-team-id", AwayTeamId)));
        Assert.Single(Regex.Matches(final, "data-batting-player-id=\"v3d0akr1chosb9hc\""));
        Assert.Equal(
            ["Amanda Gianelloni", "2B", "5", "1", "3", "0", "0", "0", "3", "0", "0", "1", "1", "0", "0", "0", "0"],
            HtmlAssert.Cells(HtmlAssert.TableRow(final, "data-batting-player-id", "v3d0akr1chosb9hc")));
    }

    [Fact]
    public async Task OlderBoxscore_DoesNotRegressNewerState()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        // Ingest out of capture order: files can arrive late or be replayed after a restart.
        await site.IngestBoxscoreAsync(FinalBoxscore);
        var beforeReplay = await site.GetPageAsync($"/games/{GameId}");

        await site.IngestBoxscoreAsync(EarlyBoxscore);
        var afterReplay = await site.GetPageAsync($"/games/{GameId}");

        Assert.Equal(beforeReplay, afterReplay);
    }

    [Fact]
    public async Task EmptyShellBoxscore_IngestsAsNothing()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        // The provider serves 786-byte empty shells for unplayed games: Not Started,
        // blank team ids, null line/players. Ingesting one must succeed and change nothing.
        await site.IngestBoxscoreAsync("boxscore-zt2mnfuxzjr3dbaw-20260803T005315Z.json");

        var html = await site.GetPageAsync("/games/zt2mnfuxzjr3dbaw");
        Assert.Contains("No box score", html);
    }

    [Fact]
    public async Task BoxscorePage_ForGameWithoutBoxscoreData_ShowsTheScheduledGame()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        // Not started at capture time, so no boxscore payload exists for it.
        var html = await site.GetPageAsync("/games/v7zr9elz0xc5lqbw");

        Assert.Contains("Boston Hunters", html);
        Assert.Contains("Los Angeles Queens", html);
        Assert.Contains("Not Started", html);
        Assert.Contains("No box score", html);

        // No linescore, so there is no score to lead with — and the status stays on the
        // meta line, which is the only place left to say it.
        Assert.DoesNotContain("data-scoreboard", html);
    }

    [Fact]
    public async Task BoxscorePage_ForUnknownGame_Returns404()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        var response = await site.GetAsync("/games/nosuchgameid0000");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>The scoreboard block above the linescore.</summary>
    private static string Scoreboard(string html)
    {
        var match = Regex.Match(html, """<div[^>]*data-scoreboard[\s>].*?</div>""", RegexOptions.Singleline);
        Assert.True(match.Success, "No scoreboard found on the page.");
        return match.Value;
    }

    /// <summary>One club's side of the scoreboard: its run total, then its name.</summary>
    private static List<string> ScoreboardTeam(string scoreboard, string teamId)
    {
        var line = Regex.Match(
            scoreboard, $"""<li[^>]*data-scoreboard-team-id="{teamId}".*?</li>""", RegexOptions.Singleline);
        Assert.True(line.Success, $"No scoreboard line for team \"{teamId}\".");
        return Regex.Matches(line.Value, """<(span|strong)>(.*?)</\1>""", RegexOptions.Singleline)
            .Select(m => WebUtility.HtmlDecode(m.Groups[2].Value).Trim())
            .ToList();
    }

    /// <summary>The markup of the given team's batting or pitching table.</summary>
    private static string Table(string html, string kind, string teamId) =>
        HtmlAssert.Table(html, $"data-{kind}-team-id", teamId);

    /// <summary>Player provider ids in document order within a batting or pitching table.</summary>
    private static List<string> PlayerIds(string table, string kind) =>
        Regex.Matches(table, $"data-{kind}-player-id=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
}
