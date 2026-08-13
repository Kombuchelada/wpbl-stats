using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WpblStats.Data;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// Ingesting a games index takes two saves — the upserts, then the superseded-entry
/// mapping over the rows they landed (ADR-0006, <see cref="SupersededEntryTests"/>). A
/// reader must not be able to see the state between them: there the entries the provider
/// abandoned at first pitch are stored with nothing yet saying so, so the schedule carries
/// the same game twice, one of the two permanently "Not Started" (issue #110).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class AbandonedEntryRaceTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";

    [Fact]
    public async Task TheScheduleNeverRendersAnAbandonedEntry_WhileAGamesIndexIsHalfSaved()
    {
        var reader = new ScheduleReader();
        await using var site = await SiteHarness.StartAsync(postgres, services => Watch(services, reader));

        // Each fetch happens at a save the site has just made, on the saving thread but
        // from outside its transaction — the position a reader is in whose request lands
        // mid-poll.
        using (reader.Watching(site.GetHomePageAsync))
            await site.IngestGamesIndexAsync(GamesSnapshot);

        // The snapshot holds 32 entries and 30 games. Every schedule fetched during the
        // ingest is one of those two states whole — the empty one it started from or the
        // finished one — and never the half-resolved 32, where both entries for each
        // abandoned fixture are still on the page. Stated as a set rather than as "always
        // 0" because the site's own ingest job saves on its own clock, and a fetch that
        // lands after the whole snapshot is in is entitled to show it.
        Assert.NotEmpty(reader.Observations);
        Assert.All(reader.Observations, games => Assert.Contains(games, new[] { 0, 30 }));
        Assert.Equal(30, HtmlAssert.GameRowCount(await site.GetHomePageAsync()));
    }

    /// <summary>
    /// Re-registers the site's database context with the reader attached to it. An
    /// interceptor can only be added where the context's options are built, and the site
    /// builds them in <c>Program</c> — so the registration is replaced rather than
    /// decorated, and it has to be kept in step with the one there: an option added at
    /// <c>Program.cs</c> reaches every other test's site and not this one. The connection
    /// string still comes from configuration, which is what the harness sets, so this
    /// stays the site's own database.
    /// </summary>
    private static void Watch(IServiceCollection services, IInterceptor reader)
    {
        services.RemoveAll<WpblDbContext>();
        services.RemoveAll<DbContextOptions>();
        services.RemoveAll<DbContextOptions<WpblDbContext>>();
        services.AddDbContext<WpblDbContext>((provider, options) => options
            .UseNpgsql(provider.GetRequiredService<IConfiguration>().GetConnectionString("wpbl"))
            .AddInterceptors(reader));
    }

    /// <summary>
    /// Fetches the schedule at every save the site makes while it is watching, and counts
    /// the games it renders. Sited on the change tracker rather than in a polling thread
    /// because that is the only place the window is reachable on purpose: it is one round
    /// trip wide, and a racing reader would find it or not.
    /// </summary>
    private sealed class ScheduleReader : SaveChangesInterceptor
    {
        // The site's own ingest job saves on its own clock while this is watching, so both
        // the flag and the list are reached from more than one thread. The flag follows
        // the flow that is fetching rather than the reader, so a background save can never
        // blank the observation of the save under test.
        private readonly AsyncLocal<bool> _fetching = new();
        private readonly List<int> _observations = [];

        private Func<Task<string>>? _fetch;

        public IReadOnlyList<int> Observations
        {
            get { lock (_observations) return _observations.ToList(); }
        }

        /// <summary>Watches every save until the returned scope is disposed.</summary>
        public IDisposable Watching(Func<Task<string>> fetch)
        {
            _fetch = fetch;
            return new Scope(() => _fetch = null);
        }

        public override async ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (_fetch is not { } fetch || _fetching.Value)
                return result;

            _fetching.Value = true;
            try
            {
                var games = HtmlAssert.GameRowCount(await fetch());
                lock (_observations)
                    _observations.Add(games);
            }
            finally
            {
                _fetching.Value = false;
            }

            return result;
        }

        private sealed class Scope(Action dispose) : IDisposable
        {
            public void Dispose() => dispose();
        }
    }
}
