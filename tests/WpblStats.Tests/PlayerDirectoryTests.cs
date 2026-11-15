using System.Net;
using WpblStats.Capture;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The league's WordPress player directory as it reaches a page: archived by capture,
/// applied to players the stats feed already produced, and rendered as a portrait and a
/// biography (issue #33). The join is on the Presto player id, never on a name.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PlayerDirectoryTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string FinalBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string Directory = "wp-players-20260805T190528Z.json";

    private const string GianelloniId = "v3d0akr1chosb9hc";
    private const string DumaisId = "lx8fhakk17z85naw";
    private const string EckertId = "wqe4emzjph7jjxbe";

    private static async Task<SiteHarness> StartWithDirectoryAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);
        await site.IngestPlayerDirectoryAsync(Directory);
        return site;
    }

    [Fact]
    public async Task PlayerPage_ShowsThePortraitBioAndHometownTheFeedNeverHad()
    {
        await using var site = await StartWithDirectoryAsync(postgres);

        var html = await site.GetPageAsync($"/players/{GianelloniId}");

        Assert.Contains("data-player-portrait", html);
        Assert.Contains("src=\"https://i0.wp.com/", html);
        Assert.Contains("Amanda Gianelloni is a trailblazer", html);
        Assert.Contains("New Orleans, Louisiana, USA", WebUtility.HtmlDecode(html));
        // The feed's own facts still lead the strip.
        Assert.Contains("#5 · Bats R · Throws R · San Francisco Firebells · 2B",
            WebUtility.HtmlDecode(html));
    }

    [Fact]
    public async Task AHotlinkedPortrait_CreditsTheLeaguesOwnPage()
    {
        await using var site = await StartWithDirectoryAsync(postgres);

        var html = await site.GetPageAsync($"/players/{GianelloniId}");

        Assert.Contains("data-player-credit", html);
        Assert.Contains("href=\"https://www.womensprobaseballleague.com/players/amanda-gianelloni/\"", html);
    }

    [Fact]
    public async Task APlayerWithNoBio_StillGetsAWorkingPage()
    {
        await using var site = await StartWithDirectoryAsync(postgres);

        var html = await site.GetPageAsync($"/players/{DumaisId}");

        Assert.Contains("data-player-portrait", html);
        Assert.DoesNotContain("data-player-prose", html);
    }

    [Fact]
    public async Task APlayerTheDirectoryHasNoRecordOf_KeepsHerFeedOnlyPage()
    {
        await using var site = await StartWithDirectoryAsync(postgres);

        // Eckert played in the archived game but is not in this directory page.
        var html = await site.GetPageAsync($"/players/{EckertId}");

        Assert.Contains("Niki Eckert", html);
        Assert.Contains("data-player-portrait-empty", html);
        Assert.DoesNotContain("data-player-credit", html);
    }

    [Fact]
    public async Task TheLeaguesSpelling_BecomesTheNameEverySurfaceRenders()
    {
        await using var site = await StartWithDirectoryAsync(postgres);

        // The feed serves this id's name with two replacement characters; the league's
        // own record is the authority, and it reaches the heading and the page title.
        var html = WebUtility.HtmlDecode(await site.GetPageAsync($"/players/{DumaisId}"));

        Assert.Contains("<h1>Maïka Dumais</h1>", html);
        Assert.Contains("<title>Maïka Dumais — WPBL stats</title>", html);
        Assert.DoesNotContain('�', html);
    }

    [Fact]
    public async Task OnlyHandlesThatSurviveValidation_AreLinked()
    {
        await using var site = await StartWithDirectoryAsync(postgres);

        var html = await site.GetPageAsync($"/players/{GianelloniId}");

        Assert.Contains("href=\"https://instagram.com/Amandagianelloni\"", html);
        Assert.Contains("href=\"https://x.com/Amandaagee06\"", html);
        // She has no YouTube account, so no dead link stands in for one.
        Assert.DoesNotContain("youtube.com", html);
    }

    /// <summary>
    /// Series A game 1 in Boston, 2026-09-11 — a postseason game, and so one carrying the
    /// postseason's new player ids (docs/api-recon.md caveat 53).
    /// </summary>
    private const string PostseasonGamesSnapshot = "games-index-5x0sxr7m1ntzd1z4-20260919T235354Z.json";

    private const string PostseasonBoxscore = "boxscore-5x0sxr7m1ntzd1z4-20260914T200058Z.json";

    /// <summary>
    /// Dumais's record, which names her regular-season id, and Benach's, which names no id
    /// at all — both as the directory served them on 2026-11-11.
    /// </summary>
    private const string AliasedDirectory = "wp-players-20261111T030923Z-aliased.json";

    private static async Task<SiteHarness> StartWithPostseasonAsync(
        PostgresFixture postgres, string directory)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(PostseasonGamesSnapshot);
        await site.IngestBoxscoreAsync(PostseasonBoxscore);
        await site.IngestPlayerDirectoryAsync(directory);
        return site;
    }

    [Theory]
    // Dumais's postseason id, which the feed spells "Maika Dumais". Her record names only
    // her regular-season id, so the alias names the record by that.
    [InlineData("474eytjz3ncrqkxt", "Maïka Dumais", "maika-dumais")]
    // Benach's postseason id. Her record carries no stats_player_id at all, so the alias
    // names it by its slug.
    [InlineData("gwnsxjnoq1owclex", "Paloma Benach", "paloma-benach")]
    public async Task AnIdNoRecordNames_ButAnAliasDoes_GetsHerRecord(
        string providerId, string leagueName, string slug)
    {
        await using var site = await StartWithPostseasonAsync(postgres, AliasedDirectory);

        var html = WebUtility.HtmlDecode(await site.GetPageAsync($"/players/{providerId}"));

        Assert.Contains($"<h1>{leagueName}</h1>", html);
        Assert.Contains("data-player-portrait", html);
        Assert.DoesNotContain("data-player-portrait-empty", html);
        Assert.Contains($"href=\"https://www.womensprobaseballleague.com/players/{slug}/\"", html);
    }

    [Fact]
    public async Task ARecordThatNamesAnIdItself_WinsOverAnAliasForIt()
    {
        // Benach's record re-pointed at Dumais's postseason id, and listed ahead of Dumais's
        // own record: the league's own join is the authority, and the alias table only
        // speaks for an id the league names nowhere.
        await using var site = await StartWithPostseasonAsync(
            postgres, "wp-players-a-record-names-an-aliased-id.json");

        var html = WebUtility.HtmlDecode(await site.GetPageAsync("/players/474eytjz3ncrqkxt"));

        Assert.Contains("<h1>Paloma Benach</h1>", html);
    }

    [Fact]
    public async Task ADirectorySnapshotInTheArchive_ReachesThePage()
    {
        // The whole path, as production runs it: capture's key shape, the ingest job's
        // poll, the page. Nothing else in this suite proves the prefix is scanned.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        await site.ArchiveFixtureAsync(
            LeagueCollection.Players.SnapshotKey("20260805T190528.000000Z", 1), Directory);

        await site.WaitForPageAsync($"/players/{GianelloniId}",
            html => html.Contains("data-player-portrait"));
    }
}
