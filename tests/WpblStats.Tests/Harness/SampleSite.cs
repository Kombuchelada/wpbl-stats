using Microsoft.Extensions.DependencyInjection;

namespace WpblStats.Tests.Harness;

/// <summary>
/// The site as the whole-page suites want it: every page type rendering, from the same
/// archived snapshots. A policy test — CSS, assets, SEO, stat tables — is about what every
/// page has in common, so which fixtures produce those pages is not part of what it
/// asserts, and repeating the constants and the ingest calls in each suite only meant a
/// fixture swap touched five files (issue #32).
/// </summary>
/// <remarks>
/// A suite about one page's content still seeds its own: naming the snapshot next to the
/// assertion is the point when the assertion is about what that snapshot contains.
/// </remarks>
public static class SampleSite
{
    public const string GamesSnapshot = "games-index-20260803T031324Z.json";
    public const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    public const string LaNyBoxscore = "boxscore-8alsgvzc90ypwphl-20260803T164856Z.json";
    public const string PlayerDirectory = "wp-players-20260805T190528Z.json";
    public const string StandingsSnapshot = "standings-c9sgab9f9yx00z75-20260809T021434Z.json";

    /// <summary>The game, team and players the representative URLs below point at.</summary>
    public const string GameId = "qk2oug9ikob2a1hl";

    public const string SfTeamId = "vhubhz8li07tmgq8";
    public const string GianelloniId = "v3d0akr1chosb9hc";
    public const string BenitesId = "6fn9036v8jpxmptb";

    /// <summary>
    /// Every page type, one representative URL each. A page type added to the site belongs
    /// here, which is what puts it under every policy suite at once.
    /// </summary>
    public static readonly string[] PageTypes =
    [
        "/",
        "/about",
        "/players",
        "/leaders/batting",
        "/leaders/pitching",
        $"/games/{GameId}",
        $"/players/{GianelloniId}",
        $"/teams/{SfTeamId}",
        "/quarantine",
        "/styleguide",
    ];

    /// <summary>
    /// A running site with every page type populated: the schedule, two box scores, and
    /// the player directory behind the portrait a player page hotlinks in production.
    /// </summary>
    /// <param name="withStandings">
    /// Also ingests the league's table, which the home page renders only once a standings
    /// snapshot exists. Off by default so a suite that says nothing about standings pays
    /// neither the ingest nor the surprise of a sixth table appearing on the home page.
    /// </param>
    /// <param name="configureServices">
    /// Passed through to <see cref="SiteHarness.StartAsync"/>, for a suite that needs the
    /// running site altered rather than the data — the freshness snapshot's tests arriving
    /// on the admin listener being the case that added this.
    /// </param>
    public static async Task<SiteHarness> StartAsync(
        PostgresFixture postgres,
        bool withStandings = false,
        Action<IServiceCollection>? configureServices = null)
    {
        var site = await SiteHarness.StartAsync(postgres, configureServices);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        await site.IngestBoxscoreAsync(LaNyBoxscore);
        await site.IngestPlayerDirectoryAsync(PlayerDirectory);
        if (withStandings)
            await site.IngestStandingsAsync(StandingsSnapshot);
        return site;
    }
}
