using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class SchedulePageTests(PostgresFixture postgres)
{
    // Real archived snapshots of GET /v1/games. In the earlier one game qk2oug9ikob2a1hl is
    // in progress; in the later one it has gone final (11-3 away win).
    private const string EarlySnapshot = "games-index-20260803T004813Z.json";
    private const string LateSnapshot = "games-index-20260803T031324Z.json";

    // A later one, holding the only two games the provider ever labelled "Final - 8
    // innings": uqnlzivjhyjg4cj9, which really did go to extras, and oxmfgfm084vlisfi,
    // which played seven and had the clock rolled past the last out (api-recon caveat 39).
    private const string EightInningsSnapshot = "games-index-20260814T161403Z.json";

    /// <summary>
    /// Fixtures in the snapshot, which is not the same as entries in it: two of the 32 are
    /// ones the provider abandoned at first pitch and replaced with a new id, and the site
    /// renders the game rather than both entries (issue #16, SupersededEntryTests).
    /// </summary>
    private const int Fixtures = 30;

    [Fact]
    public async Task HomePage_ListsEveryGameTheSnapshotDescribes()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(EarlySnapshot);

        var html = await site.GetHomePageAsync();

        Assert.Equal(Fixtures, GameRowCount(html));

        // The completed game shows teams, score, and status.
        var finalRow = GameRow(html, "8alsgvzc90ypwphl");
        Assert.Contains("Los Angeles Queens", finalRow);
        Assert.Contains("New York Heights", finalRow);
        Assert.Contains("10&#x2013;8", finalRow); // away–home score

        // "Final", though the provider says "Final - Weather Delay" in this snapshot and
        // plain "Final" in one taken six days later (api-recon caveat 32) — see
        // HomePage_SaysFinalAndNothingElse below.
        Assert.Contains("Final", finalRow);
        Assert.DoesNotContain("Weather Delay", finalRow);

        // The in-progress game shows its live status.
        Assert.Contains("In Progress - Top of 3rd", GameRow(html, "qk2oug9ikob2a1hl"));

        // Unplayed games are listed with their status and no score.
        Assert.Equal(28, Regex.Matches(html, "Not Started").Count);
    }

    [Fact]
    public async Task HomePage_LinksEveryGameToItsBoxscore()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(EarlySnapshot);

        var html = await site.GetHomePageAsync();

        // Every schedule row carries a stable link to its box score page.
        var gameIds = Regex.Matches(html, "data-game-id=\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(Fixtures, gameIds.Count);
        foreach (var gameId in gameIds)
            Assert.Contains($"href=\"/games/{gameId}\"", GameRow(html, gameId));
    }

    [Fact]
    public async Task IngestingSamePayloadTwice_YieldsIdenticalPage()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        await site.IngestGamesIndexAsync(EarlySnapshot);
        var first = await site.GetHomePageAsync();

        await site.IngestGamesIndexAsync(EarlySnapshot);
        var second = await site.GetHomePageAsync();

        Assert.Equal(first, second);
        Assert.Equal(Fixtures, GameRowCount(second));
    }

    [Fact]
    public async Task NewerSnapshot_UpdatesGamesInPlace()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        await site.IngestGamesIndexAsync(EarlySnapshot);
        await site.IngestGamesIndexAsync(LateSnapshot);

        var html = await site.GetHomePageAsync();

        // Still one row per game — the newer snapshot updated rows rather than adding them.
        Assert.Equal(Fixtures, GameRowCount(html));

        // The game that finished between the two snapshots now shows its final state.
        var row = GameRow(html, "qk2oug9ikob2a1hl");
        Assert.Contains("Final", row);
        Assert.DoesNotContain("In Progress", row);
        Assert.Contains("11&#x2013;3", row); // away–home score
    }

    [Fact]
    public async Task OlderSnapshot_DoesNotRegressNewerState()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        // Ingest out of capture order: files can arrive late or be replayed after a restart.
        await site.IngestGamesIndexAsync(LateSnapshot);
        var beforeReplay = await site.GetHomePageAsync();

        await site.IngestGamesIndexAsync(EarlySnapshot);
        var afterReplay = await site.GetHomePageAsync();

        Assert.Equal(beforeReplay, afterReplay);
        Assert.Contains("11&#x2013;3", GameRow(afterReplay, "qk2oug9ikob2a1hl"));
    }

    [Fact]
    public async Task HomePage_SaysFinalAndNothingElse()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(EightInningsSnapshot);

        var html = await site.GetHomePageAsync();

        // Neither row says how many innings, and that is deliberate on both: the count is
        // simply wrong on one of them, and on the other the provider will not hold the
        // label still — it alternates with a bare "Final" from snapshot to snapshot. A
        // schedule has no play-by-play to tell those apart, so it says the part that is
        // always true and leaves the count to the boxscore's linescore.
        foreach (var gameId in new[] { "uqnlzivjhyjg4cj9", "oxmfgfm084vlisfi" })
        {
            var row = GameRow(html, gameId);
            Assert.Contains("Final", row);
            Assert.DoesNotContain("innings", row);
        }

        // The whole suffix goes, not a list of known ones: nine of the ten finals in this
        // snapshot arrive as a bare "Final" already, and what the provider hangs off the
        // other one is its own working note, revised on its own schedule.
        Assert.Equal(10, Regex.Matches(html, ">Final<").Count);
    }

    [Fact]
    public async Task HomePage_StillSaysWhereALiveGameHasGotTo()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(EarlySnapshot);

        var html = await site.GetHomePageAsync();

        // Only a finished game is flattened. A live game's half-inning is the reason the
        // column is worth reading at all, and it survives intact.
        Assert.Contains("In Progress - Top of 3rd", GameRow(html, "qk2oug9ikob2a1hl"));
    }

    private static int GameRowCount(string html) =>
        Regex.Matches(html, "data-game-id=").Count;

    /// <summary>The single table row rendered for the given provider game id.</summary>
    private static string GameRow(string html, string gameId) =>
        HtmlAssert.TableRow(html, "data-game-id", gameId);
}
