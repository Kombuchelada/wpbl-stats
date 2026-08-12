using Microsoft.EntityFrameworkCore;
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

        // The row is still there, holding the last state that reached it. It is not
        // rendered, because this entry is also the one the provider abandoned for the Aug 2
        // game (issue #16) — but that is a decision about what to show, not an erasure, and
        // the values the skipped snapshot could not carry are still the ones on the row.
        var ghost = await site.QueryAsync(async db => await db.Games
            .Where(g => g.ProviderId == GhostGameId)
            .Select(g => new { g.Status, g.HomeTeam!.Name, Away = g.AwayTeam!.Name })
            .SingleOrDefaultAsync());

        Assert.NotNull(ghost);
        Assert.Equal("Not Started", ghost.Status);
        Assert.Equal("Boston Hunters", ghost.Name);
        Assert.Equal("San Francisco Firebells", ghost.Away);

        // And the rest of the newer snapshot did ingest: the entry it collides with renders.
        Assert.Contains("data-game-id=\"qk2oug9ikob2a1hl\"", await site.GetHomePageAsync());
    }
}
