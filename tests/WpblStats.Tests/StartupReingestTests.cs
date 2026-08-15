using Microsoft.EntityFrameworkCore;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// A deployed fix to how a boxscore is parsed or reconciled reaches the games it fixes
/// without anyone deleting a ledger row: every quarantined game is re-derived from its own
/// snapshot once per process start (issue #72). Before that, a fix shipped and the game
/// stayed quarantined — its snapshot was ledgered, so no poll would ever read it again.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class StartupReingestTests(PostgresFixture postgres)
{
    private const string GamesKey = "rest/games/20260803T031324Z.json";
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string GameId = "qk2oug9ikob2a1hl";
    private const string BoxscoreKey = $"rest/boxscore/{GameId}/20260803T025118Z.json";
    private const string FinalBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string CorruptedBoxscore = "boxscore-corrupted-gianelloni-hits.json";

    /// <summary>The player the corrupted snapshot disagrees about, and so the one line it withholds.</summary>
    private const string GianelloniId = "v3d0akr1chosb9hc";

    [Fact]
    public async Task AQuarantinedGame_IsReDerivedFromItsOwnSnapshotOnStartup()
    {
        await using var site = await StartQuarantinedAsync();

        // What a parser or derivation fix does to a game already ingested: the same key,
        // the same ledger entry, a different reading of the bytes. The archive is
        // append-only in production, so rewriting the object is the only way to stand a
        // code change up in a test — what is under test is that the object is read at all.
        await site.ArchiveFixtureAsync(BoxscoreKey, FinalBoxscore);
        await site.RestartAsync();

        var quarantine = await site.WaitForPageAsync(
            "/quarantine", html => html.Contains("data-quarantine-empty", StringComparison.Ordinal));
        Assert.DoesNotContain($"data-quarantined-game-id=\"{GameId}\"", quarantine);

        // The point of lifting it: the line the quarantine withheld is derived again, with
        // no snapshot having arrived and no SQL having been run.
        Assert.True(await site.QueryAsync(db => db.DerivedBattingLines
            .AnyAsync(line => line.Player!.ProviderId == GianelloniId && line.Game!.ProviderId == GameId)));
    }

    [Fact]
    public async Task AQuarantinedGameWhoseSnapshotIsGone_LeavesTheJobIngesting()
    {
        await using var site = await StartQuarantinedAsync();

        // A snapshot the archive no longer holds is the one failure this sweep can hit on
        // every start, and it runs before the drain — so it has to cost the game it names
        // and nothing else.
        File.Delete(Path.Combine(site.ArchiveRoot, BoxscoreKey.Replace('/', Path.DirectorySeparatorChar)));
        await site.RestartAsync();

        const string laterKey = "rest/games/20260803T031424Z.json";
        await site.ArchiveFixtureAsync(laterKey, GamesSnapshot);
        await site.WaitForIngestAsync(laterKey);

        Assert.Contains($"data-quarantined-game-id=\"{GameId}\"", await site.GetPageAsync("/quarantine"));
    }

    /// <summary>A site holding one quarantined game, ingested through the real job so the
    /// snapshot behind it is ledgered and stamped on the game.</summary>
    private async Task<SiteHarness> StartQuarantinedAsync()
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.ArchiveFixtureAsync(GamesKey, GamesSnapshot);
        await site.ArchiveFixtureAsync(BoxscoreKey, CorruptedBoxscore);
        await site.WaitForIngestAsync(BoxscoreKey);

        Assert.Contains($"data-quarantined-game-id=\"{GameId}\"", await site.GetPageAsync("/quarantine"));
        return site;
    }
}
