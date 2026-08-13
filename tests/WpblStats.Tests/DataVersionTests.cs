using System.Reflection;
using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;
using WpblStats.Data;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The data version answers one question — "would a reader see something different?" —
/// because every cached page is keyed on it. Provenance is the trap: capture writes a new
/// snapshot every poll, so the Archive keys stamped on rows differ on every cycle even when
/// no stat moved, and counting those as changes invalidated every page once a minute
/// forever (issue #94).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class DataVersionTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string GameId = "qk2oug9ikob2a1hl";
    private const string EarlyBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T004813Z.json";
    private const string FinalBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string StandingsSnapshot = "standings-c9sgab9f9yx00z75-20260809T021434Z.json";

    [Fact]
    public async Task GamesIndex_ReingestedUnderANewKey_LeavesTheVersionAlone()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot, "rest/games/20260803T031324Z.json");

        // Rows arriving is a change a reader sees, so the first ingest has to have moved it.
        var scheduled = await VersionAsync(site);
        Assert.True(scheduled > 0, $"Ingesting a games index into an empty site left the version at {scheduled}.");

        // The same payload, captured a minute later: production's every-60-seconds case.
        await site.IngestGamesIndexAsync(GamesSnapshot, "rest/games/20260803T031424Z.json");

        Assert.Equal(scheduled, await VersionAsync(site));
    }

    [Fact]
    public async Task GamesIndex_ReingestedUnderANewKey_StillRecordsTheNewerProvenance()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot, "rest/games/20260803T031324Z.json");

        var later = "rest/games/20260803T031424Z.json";
        await site.IngestGamesIndexAsync(GamesSnapshot, later);

        // Holding the version flat must not cost the row its source: the fix excludes
        // provenance from the *check*, never from the write (ADR-0007, issue #64).
        var key = await site.QueryAsync(db => db.Games
            .Where(g => g.ProviderId == GameId)
            .Select(g => g.GamesIndexSnapshotKey)
            .SingleAsync());
        Assert.Equal(later, key);
    }

    [Fact]
    public async Task Boxscore_ReingestedUnderANewKey_LeavesTheVersionAlone()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore, $"rest/boxscore/{GameId}/20260803T025118Z.json");

        var final = await VersionAsync(site);

        // A game that has stopped moving is still captured every poll; the same numbers
        // arriving again are not news, whatever key they arrive under.
        await site.IngestBoxscoreAsync(FinalBoxscore, $"rest/boxscore/{GameId}/20260803T025218Z.json");

        Assert.Equal(final, await VersionAsync(site));
    }

    [Fact]
    public async Task Boxscore_WithChangedStats_BumpsTheVersion()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(EarlyBoxscore, $"rest/boxscore/{GameId}/20260803T004813Z.json");

        var early = await VersionAsync(site);

        // The same game two hours on — a real change, and the whole point of the version.
        await site.IngestBoxscoreAsync(FinalBoxscore, $"rest/boxscore/{GameId}/20260803T025118Z.json");

        Assert.True(
            await VersionAsync(site) > early,
            "A boxscore whose stats changed left the version alone, so no cached page would show it.");
    }

    [Fact]
    public async Task Standings_ReingestedUnderANewKey_LeaveTheVersionAlone()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestStandingsAsync(StandingsSnapshot, "rest/standings/20260809T021434Z.json");

        var published = await VersionAsync(site);

        await site.IngestStandingsAsync(StandingsSnapshot, "rest/standings/20260809T021534Z.json");

        Assert.Equal(published, await VersionAsync(site));
    }

    private static Task<long> VersionAsync(SiteHarness site) =>
        site.QueryAsync(db => DataVersions.CurrentAsync(db, CancellationToken.None));
}

/// <summary>
/// Nothing forces a provenance column to say it is one, and an unmarked one is silently
/// back to bumping the version every minute — a regression no page would look wrong for.
/// The Archive key columns all end in <c>SnapshotKey</c>, so the naming can stand watch.
/// </summary>
public sealed class ProvenanceMarkingTests
{
    [Fact]
    public void EveryArchiveKeyColumn_IsMarkedAsProvenance()
    {
        var unmarked = typeof(Game).Assembly.GetTypes()
            .Where(type => type.Namespace == typeof(Game).Namespace)
            .SelectMany(type => type.GetProperties())
            .Where(property => property.Name.EndsWith("SnapshotKey", StringComparison.Ordinal))
            .Where(property => property.GetCustomAttribute<ProvenanceAttribute>() is null)
            .Select(property => $"{property.DeclaringType!.Name}.{property.Name}")
            .ToList();

        Assert.True(
            unmarked.Count == 0,
            $"Archive key columns missing [Provenance]: {string.Join(", ", unmarked)} — each one "
            + "bumps the data version on every poll and flushes every cached page (issue #94).");
    }
}
