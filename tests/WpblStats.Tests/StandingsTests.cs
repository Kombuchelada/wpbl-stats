using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The standings are the league's own table, ingested rather than computed
/// (docs/api-recon.md caveat 4), so these are tests about showing what the provider
/// published — not about arithmetic this site no longer does.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class StandingsTests(PostgresFixture postgres)
{
    // The games index creates the seasons and teams a standings snapshot names.
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";

    /// <summary>
    /// A real capture from 2026-08-09. Its bottom two teams are ranked 3rd equal, and the
    /// provider lists the worse run differential first — which is why nothing here sorts.
    /// </summary>
    private const string StandingsSnapshot = "standings-c9sgab9f9yx00z75-20260809T021434Z.json";

    /// <summary>The same table four days earlier, hand-edited: a different leader, no tie.</summary>
    private const string EarlierStandingsSnapshot = "standings-superseded.json";

    /// <summary>
    /// The postseason's own provider season (docs/api-recon.md caveat 55): one Series A
    /// game, played, which creates the season and the <b>team id aliases</b> of its two clubs.
    /// </summary>
    private const string PlayoffsGamesSnapshot = "games-index-5x0sxr7m1ntzd1z4-20260919T235354Z.json";

    /// <summary>
    /// The table the provider serves for that season, from the Archive on 2026-11-14 —
    /// four team id aliases with their postseason records — trimmed to the two clubs
    /// the games index above names, because standings ingest refuses a team it has not
    /// created.
    /// </summary>
    private const string PlayoffsStandingsSnapshot = "standings-i6lv598xq7fqc0z7-20261114T201700Z-trimmed.json";

    /// <summary>
    /// A later regular season's games index (the synthetic 2027 one MultiSeasonTests uses),
    /// with no standings captured for that season yet.
    /// </summary>
    private const string SecondSeasonGamesSnapshot = "games-index-second-season.json";
    private const string SecondSeasonGameId = "x2027gamex000001";

    private const string Queens = "v4gisr4rbgmn67b0";
    private const string Heights = "fttth861nft1j2s7";
    private const string Firebells = "vhubhz8li07tmgq8";
    private const string Hunters = "9f08or2mffx81409";

    [Fact]
    public async Task HomePage_ShowsTheLeaguesPublishedStandings()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestStandingsAsync(StandingsSnapshot);

        var html = await site.GetHomePageAsync();

        // The provider's order, verbatim. Boston ahead of New York on a shared rank is
        // the load-bearing part: they are level on record and Boston is 13 runs worse, so
        // no ordering this site could invent puts it there.
        Assert.Equal([Queens, Firebells, Hunters, Heights], StandingsOrder(html));

        AssertStandingsRow(html, Queens, "Los Angeles Queens", "3", "1", ".750", "—", "+12");
        AssertStandingsRow(html, Firebells, "San Francisco Firebells", "2", "2", ".500", "1.0", "+1");
        AssertStandingsRow(html, Hunters, "Boston Hunters", "1", "2", ".333", "1.5", "-13");
        AssertStandingsRow(html, Heights, "New York Heights", "1", "2", ".333", "1.5", "0");
    }

    /// <summary>
    /// The postseason is filed under a season of its own with a newer id, and the provider
    /// serves a table for that season too (caveat 55). The home page's table is still the
    /// regular season's (CONTEXT.md, <b>Standings</b>), and once that season is played out
    /// it says so — which a page reading the playoffs season could not, since that season
    /// has no regular-season end to have reached.
    /// </summary>
    [Fact]
    public async Task HomePage_ShowsTheRegularSeasonsTable_ThoughThePlayoffsSeasonHasOne()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestStandingsAsync(StandingsSnapshot);
        await site.IngestGamesIndexAsync(PlayoffsGamesSnapshot);
        await site.IngestStandingsAsync(PlayoffsStandingsSnapshot);

        // What lets the heading tell the two seasons' tables apart.
        await site.PlayOutTheRegularSeasonAsync();

        var html = await site.GetHomePageAsync();

        Assert.Equal([Queens, Firebells, Hunters, Heights], StandingsOrder(html));
        Assert.Contains("Final regular-season standings", html);
    }

    /// <summary>
    /// A new season's first games arrive before the league's first table for it. Until that
    /// table is captured the home page keeps the last one it has rather than going blank on
    /// opening day — a regular season's table, never the playoffs' (caveat 55).
    /// </summary>
    [Fact]
    public async Task HomePage_KeepsLastSeasonsTable_UntilTheNewSeasonHasOne()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestStandingsAsync(StandingsSnapshot);
        await site.IngestGamesIndexAsync(SecondSeasonGamesSnapshot);

        var html = await site.GetPageAsync("/");

        Assert.Contains($"data-game-id=\"{SecondSeasonGameId}\"", html);
        Assert.Equal([Queens, Firebells, Hunters, Heights], StandingsOrder(html));
    }

    [Fact]
    public async Task HomePage_HasNoStandingsTableUntilOneIsCaptured()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        var html = await site.GetHomePageAsync();

        // Games, and no standings: an empty six-column grid claims a table exists.
        Assert.Contains("data-game-id", html);
        Assert.DoesNotContain("data-standings", html);
    }

    [Fact]
    public async Task Standings_TakeTheSnapshotThatReachesFurthestIntoTheSeason()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestStandingsAsync(StandingsSnapshot);

        // Ingested after the newer one, as a late-arriving object would be.
        var written = await site.IngestStandingsAsync(EarlierStandingsSnapshot);

        Assert.Equal(0, written);
        var html = await site.GetHomePageAsync();
        Assert.Equal([Queens, Firebells, Hunters, Heights], StandingsOrder(html));
        AssertStandingsRow(html, Queens, "Los Angeles Queens", "3", "1", ".750", "—", "+12");
    }

    [Fact]
    public async Task Standings_AreReplacedWholesaleByANewerSnapshot()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestStandingsAsync(EarlierStandingsSnapshot);
        await site.IngestStandingsAsync(StandingsSnapshot);

        var html = await site.GetHomePageAsync();

        Assert.Equal([Queens, Firebells, Hunters, Heights], StandingsOrder(html));
        AssertStandingsRow(html, Heights, "New York Heights", "1", "2", ".333", "1.5", "0");
    }

    [Fact]
    public async Task TheIngestJob_PicksUpAStandingsSnapshotFromTheArchive()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        // The production path, under the Archive's real key layout: the job reads the
        // games index that creates the teams, then the table that ranks them.
        await site.ArchiveFixtureAsync("rest/games/20260803T031324Z.json", GamesSnapshot);
        await site.ArchiveFixtureAsync(
            "rest/standings/c9sgab9f9yx00z75/20260809T021434Z.json", StandingsSnapshot);

        var html = await site.WaitForPageAsync(
            "/", page => page.Contains("data-standings-team-id", StringComparison.Ordinal));

        Assert.Equal([Queens, Firebells, Hunters, Heights], StandingsOrder(html));
    }

    [Fact]
    public async Task Standings_WaitForTheGamesIndexThatNamesTheirTeams()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        // No season, no teams: the snapshot is refused rather than half-applied, which is
        // what makes ingest retry it once the games index lands.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => site.IngestStandingsAsync(StandingsSnapshot));
    }

    /// <summary>Provider team ids in the order the standings table lists them.</summary>
    private static IReadOnlyList<string> StandingsOrder(string html) =>
        Regex.Matches(html, """data-standings-team-id="([^"]+)""").Select(m => m.Groups[1].Value).ToList();

    /// <summary>
    /// Asserts the standings row for the team reads: name, W, L, PCT, GB, run differential.
    /// </summary>
    private static void AssertStandingsRow(
        string html, string teamId, string name, string wins, string losses, string pct, string gamesBack, string runDiff)
    {
        var row = HtmlAssert.TableRow(html, "data-standings-team-id", teamId);
        Assert.Equal([name, wins, losses, pct, gamesBack, runDiff], HtmlAssert.Cells(row));
    }
}
