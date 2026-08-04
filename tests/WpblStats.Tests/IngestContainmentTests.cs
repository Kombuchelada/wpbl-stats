using System.Net;
using Microsoft.Extensions.DependencyInjection;
using WpblStats.Core.Archive;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// Ingest runs inside the web host (ADR-0003), so nothing it can hit may take the site
/// off the air: a poisoned snapshot, an unreachable Archive, or a read that times out all
/// leave the site serving what the database already holds, and all keep retrying so the
/// job recovers on its own when the cause clears (issue #39).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class IngestContainmentTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";

    [Fact]
    public async Task APoisonedSnapshot_LeavesTheSiteServing_AndLaterSnapshotsIngesting()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        await site.ArchiveAsync(("rest/games/20260803T000000Z.json", "{ this is not a snapshot"));

        // The site is still up with the bad snapshot in front of the ingest job...
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("/")).StatusCode);

        // ...and it is still ingesting: a good snapshot behind the poisoned one arrives.
        await site.ArchiveFixtureAsync("rest/games/20260803T031324Z.json", GamesSnapshot);
        await site.WaitForPageAsync(
            "/", html => html.Contains("data-game-id=\"qk2oug9ikob2a1hl\"", StringComparison.Ordinal));
    }

    [Fact]
    public Task AnUnreachableArchive_IsRetried_AndLeavesTheSiteServing() =>
        AssertContainedAsync(() => new IOException("the bucket is unreachable"));

    [Fact]
    public Task ArchiveReadsThatTimeOut_AreRetried_AndLeaveTheSiteServing() =>
        // A timed-out S3 read arrives as a TaskCanceledException — the one failure shape
        // the job loop could mistake for its own shutdown and quietly stop on.
        AssertContainedAsync(() => new TaskCanceledException("the read timed out"));

    private async Task AssertContainedAsync(Func<Exception> failure)
    {
        var store = new FaultyArchiveStore(failure);
        await using var site = await SiteHarness.StartAsync(
            postgres, services => services.AddSingleton<IArchiveStore>(store));

        // Failing every cycle for several polls neither stops the host nor ends the job:
        // the site serves, and the next snapshot to land will still be ingested.
        await store.WaitForAttemptsAsync(3);
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("/")).StatusCode);
    }

    /// <summary>An archive store that fails every call, counting the attempts.</summary>
    private sealed class FaultyArchiveStore(Func<Exception> failure) : IArchiveStore
    {
        private int _attempts;

        public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _attempts);
            throw failure();
        }

        public Task<string> ReadAsync(string key, CancellationToken cancellationToken = default) =>
            throw failure();

        public async Task WaitForAttemptsAsync(int attempts)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (Volatile.Read(ref _attempts) < attempts)
            {
                Assert.True(DateTime.UtcNow < deadline,
                    $"The ingest job made {Volatile.Read(ref _attempts)} of {attempts} expected attempts in 30 seconds");
                await Task.Delay(100);
            }
        }
    }
}
