using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The ingest ledger survives a restart of the site that hosts it: an already-ingested
/// snapshot is never re-read, while a snapshot that failed keeps retrying and fresh
/// snapshots keep flowing (issue #13).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class IngestLedgerTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Restart_SkipsIngestedSnapshots_ButIngestsFreshOnes()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        await site.ArchiveAsync(("rest/games/a.json", Snapshot("game1")));
        await site.WaitForPageAsync("/", Lists("game1"));

        // The archive is append-only in production; rewriting a.json plants a tripwire —
        // if the restarted site re-reads it, game2 shows up on the schedule.
        await site.ArchiveAsync(
            ("rest/games/a.json", Snapshot("game1", "game2")),
            ("rest/games/b.json", Snapshot("game3")));
        await site.RestartAsync();

        var schedule = await site.WaitForPageAsync("/", Lists("game3"));
        Assert.False(Lists("game2")(schedule),
            "a.json was re-ingested after the restart despite being in the ledger");
    }

    [Fact]
    public async Task Restart_StillRetriesSnapshotsThatFailed()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        await site.ArchiveAsync(
            ("rest/games/a.json", Snapshot("game1")),
            ("rest/games/b.json", "{malformed"));
        await site.WaitForPageAsync("/", Lists("game1"));

        // The malformed snapshot never made the ledger, so once its content is readable
        // (standing in for a transient failure) the restarted site ingests it.
        await site.ArchiveAsync(("rest/games/b.json", Snapshot("game2")));
        await site.RestartAsync();

        await site.WaitForPageAsync("/", Lists("game2"));
    }

    [Fact]
    public async Task Restart_ReIngestsSnapshotsLedgeredByOlderIngestCode()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        const string key = "rest/games/a.json";
        await site.ArchiveAsync((key, Snapshot("game1")));
        await site.WaitForIngestAsync(key);

        // Standing in for the deploy: bumping IngestedSnapshot.CurrentVersion is what puts
        // a stored row below it, and a const cannot be bumped mid-test. A row written by
        // code that predates the running version is not "ingested" — that is the whole
        // claim (issue #72) — so the rewritten object is read again.
        await site.ExecuteAsync(async db =>
            (await db.IngestedSnapshots.SingleAsync(s => s.Path == key)).Version =
                IngestedSnapshot.CurrentVersion - 1);
        await site.ArchiveAsync((key, Snapshot("game1", "game2")));
        await site.RestartAsync();

        await site.WaitForPageAsync("/", Lists("game2"));

        // Marked in place rather than added: Path is unique, so a second row would fail the
        // mark and leave the snapshot replaying on every start for the life of the deploy.
        var ledgered = await site.QueryAsync(db =>
            db.IngestedSnapshots.Where(s => s.Path == key).Select(s => s.Version).ToListAsync());
        Assert.Equal([IngestedSnapshot.CurrentVersion], ledgered);
    }

    /// <summary>Whether the schedule page lists the given game.</summary>
    private static Func<string, bool> Lists(string gameId) =>
        html => html.Contains($"data-game-id=\"{gameId}\"", StringComparison.Ordinal);

    /// <summary>A minimal but parseable games-index snapshot holding the given games.</summary>
    private static string Snapshot(params string[] gameIds)
    {
        var games = gameIds.Select(id => $$"""
            {
              "game_id": "{{id}}",
              "season_id": "season1",
              "home_team_id": "teamH",
              "away_team_id": "teamA",
              "home_team_name": "Home",
              "away_team_name": "Away",
              "game_type": "regular",
              "counts_in_standings": true,
              "status": "Not Started",
              "scheduled_start": "2026-08-04T23:30:00Z",
              "updated_at": "2026-08-03T12:00:00Z",
              "state": { "home_score": 0, "away_score": 0 }
            }
            """);
        return $$"""{ "games": [ {{string.Join(",", games)}} ] }""";
    }
}
