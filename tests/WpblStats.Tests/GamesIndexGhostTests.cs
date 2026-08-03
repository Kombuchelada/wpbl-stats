using WpblStats.Core.Presto;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The blank-record ghost (api-recon caveat 3) originally arrived with blank team
/// names; from 2026-08-03T16:35Z it arrives with blank team *ids* too. An id-less
/// entry can't key a team upsert, so parsing skips it instead of halting the whole
/// games-index snapshot.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class GamesIndexGhostTests(PostgresFixture postgres)
{
    private const string OldSnapshot = "games-index-20260803T031324Z.json";
    private const string GhostSnapshot = "games-index-20260803T181511Z.json";
    private const string GhostGameId = "gnja1cz7onrn3lmt";

    [Fact]
    public async Task Parse_SkipsEntriesWithBlankTeamIds()
    {
        var json = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", GhostSnapshot));

        var payload = GamesIndexPayload.Parse(json);

        // The archived snapshot holds 32 entries; only the ghost lacks team ids.
        Assert.Equal(31, payload.Games.Count);
        Assert.Equal(1, payload.SkippedGhostEntries);
        Assert.DoesNotContain(payload.Games, g => g.GameId == GhostGameId);
    }

    [Fact]
    public async Task GhostLosingItsTeamIds_DoesNotHaltIngestion_OrEraseThePriorEntry()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        // The ghost still carried team ids in the older snapshot, so it was ingested.
        await site.IngestGamesIndexAsync(OldSnapshot);
        // The newer snapshot's id-less ghost is skipped; everything else ingests.
        await site.IngestGamesIndexAsync(GhostSnapshot);

        var html = await site.GetHomePageAsync();
        Assert.Contains($"data-game-id=\"{GhostGameId}\"", html);
    }
}
