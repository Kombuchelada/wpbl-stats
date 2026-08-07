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
