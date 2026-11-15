using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using WpblStats.Core.Domain;
using WpblStats.Core.League;
using WpblStats.Core.Presto;
using WpblStats.Data;

namespace WpblStats.Tests.Harness;

/// <summary>
/// The seam-1 harness: real Postgres (from <see cref="PostgresFixture"/>), real archived
/// payloads ingested through the real ingestor, pages served through the test host. The
/// host also runs the real in-process ingest job over <see cref="ArchiveRoot"/>: a test
/// that drops snapshots there with <see cref="ArchiveAsync"/> takes the whole production
/// path, archive to page, while <see cref="IngestGamesIndexAsync"/> and its boxscore twin
/// drive the ingestors directly — a shortcut for tests about how a payload renders rather
/// than about the job that picks it up.
/// </summary>
public sealed class SiteHarness : IAsyncDisposable
{
    private readonly string _connectionString;
    private readonly Action<IServiceCollection>? _configureServices;
    private readonly string? _environment;

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private ServerLogCapture _logs = null!;

    /// <summary>
    /// Every error the site has logged since it started. Exposed so a test can assert on
    /// what was logged and — the reason this exists — on what was logged only *once*.
    /// </summary>
    public IReadOnlyList<string> Errors => _logs.Lines;

    private SiteHarness(
        string connectionString,
        string archiveRoot,
        Action<IServiceCollection>? configureServices,
        string? environment)
    {
        _connectionString = connectionString;
        _configureServices = configureServices;
        _environment = environment;
        ArchiveRoot = archiveRoot;
    }

    /// <summary>The archive directory this site ingests from — empty until seeded.</summary>
    public string ArchiveRoot { get; }

    /// <param name="configureServices">
    /// Overrides registrations in the running site, for tests that need to inject a fault
    /// (a failing <c>IArchiveStore</c>, say) rather than arrange one through the archive.
    /// </param>
    /// <param name="environment">
    /// The hosting environment to run as, when the test is about something only the
    /// deployed site does. <c>Program.cs</c> registers <c>UseExceptionHandler</c> and HSTS
    /// only outside Development, so a test about what a reader sees when a page throws has
    /// to ask for <c>Production</c> — everything else leaves this alone and gets the
    /// default host, where an exception surfaces in the test rather than being handled
    /// (issue #182).
    /// </param>
    public static async Task<SiteHarness> StartAsync(
        PostgresFixture postgres,
        Action<IServiceCollection>? configureServices = null,
        string? environment = null)
    {
        var harness = new SiteHarness(
            await postgres.CreateDatabaseAsync(),
            Directory.CreateTempSubdirectory("wpbl-archive-").FullName,
            configureServices,
            environment);
        harness.Start();
        return harness;
    }

    /// <summary>
    /// Restarts the site against the same database and the same archive — a deploy, or a
    /// crash-restart. What the ingest ledger remembers across one of these is the point of
    /// the ledger.
    /// </summary>
    public async Task RestartAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        Start();
    }

    private void Start()
    {
        // A restart is a new host, so it gets a new log: what the previous one faulted on
        // is not an explanation for anything this one serves.
        _logs = new ServerLogCapture();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(_logs));
            if (_environment is not null)
                builder.UseEnvironment(_environment);
            builder.UseSetting("ConnectionStrings:wpbl", _connectionString);
            // Every harness gets its own archive, so a test that seeds nothing simply has
            // nothing to ingest; the short poll keeps arrival-to-page latency in seconds.
            builder.UseSetting("Archive:Root", ArchiveRoot);
            builder.UseSetting("Archive:PollSeconds", "1");
            if (_configureServices is not null)
                builder.ConfigureServices(_configureServices);
        });

        // Creating the client boots the app, which applies migrations on startup.
        _client = _factory.CreateClient();
    }

    /// <summary>Writes objects into the archive the site ingests from, addressed by store key.</summary>
    public Task ArchiveAsync(params (string Key, string Content)[] objects) =>
        LocalArchive.SeedAsync(ArchiveRoot, objects);

    /// <summary>Writes an archived fixture payload into the archive under the given key.</summary>
    public async Task ArchiveFixtureAsync(string key, string fixtureFileName) =>
        await ArchiveAsync((key, await ReadFixtureAsync(fixtureFileName)));

    /// <summary>
    /// Fetches a page until it satisfies the condition, or fails after 30 seconds, and
    /// returns the page that satisfied it.
    /// </summary>
    /// <remarks>
    /// The condition says the ingest has got this far, which is not the same claim as the
    /// ingest having finished: the first row of a snapshot to reach the page is on it while
    /// the rest of that snapshot is still landing. So a test that goes on to assert
    /// something about the finished state — a count, an absence — must wait through
    /// <see cref="WaitForIngestAsync"/> instead, or it is asserting against however far the
    /// ingest happened to have got. That is the flake in issue #108: the schedule read
    /// between a games index's rows and its supersession, counting 32 games where the site
    /// renders 30. A games index now commits both in one transaction (issue #110), so that
    /// particular window is closed at the ingestor too — but no other snapshot type makes
    /// the promise, and a test should not be relying on one it doesn't state.
    /// Waiting on a page is right when the condition *is* the assertion.
    /// </remarks>
    public async Task<string> WaitForPageAsync(string path, Func<string, bool> condition)
    {
        string? satisfied = null;
        await WaitAsync(
            async () =>
            {
                var html = await GetPageAsync(path);
                if (!condition(html))
                    return false;

                satisfied = html;
                return true;
            },
            $"{path} did not satisfy the condition");

        return satisfied!;
    }

    /// <summary>
    /// Waits until the site's ingest job has recorded the given Archive key as ingested.
    /// Stronger than waiting for a page to mention something the snapshot brought: the
    /// ledger entry is written once the whole snapshot is in, so what the page renders
    /// after this is the finished state rather than however far the ingest had got when
    /// the first row landed.
    /// </summary>
    public Task WaitForIngestAsync(string key) =>
        WaitAsync(
            () => QueryAsync(db => db.IngestedSnapshots.AnyAsync(s => s.Path == key)),
            $"{key} was not ingested");

    /// <summary>
    /// Polls until the condition holds, or fails after 30 seconds. Ingest runs on its own
    /// clock, so "the archive now holds this" and "the site has read it" are separated by
    /// a poll.
    /// </summary>
    private static async Task WaitAsync(Func<Task<bool>> condition, string failure)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"{failure} within 30 seconds");
            await Task.Delay(250);
        }
    }

    /// <summary>Ingests an archived games-index payload from Fixtures/ via the real ingestor.</summary>
    /// <param name="snapshotKey">
    /// The Archive key to record as the payload's provenance. Tests that don't care about
    /// provenance can leave it out and get <see cref="FixtureKey"/> instead.
    /// </param>
    public async Task IngestGamesIndexAsync(string fixtureFileName, string? snapshotKey = null)
    {
        var payload = GamesIndexPayload.Parse(await ReadFixtureAsync(fixtureFileName));

        await IngestAsync(db => new GamesIndexIngestor(db)
            .IngestAsync(payload, snapshotKey ?? FixtureKey(fixtureFileName)));
    }

    /// <summary>Ingests an archived boxscore payload from Fixtures/ via the real ingestor.</summary>
    /// <param name="snapshotKey">As on <see cref="IngestGamesIndexAsync"/>.</param>
    public async Task IngestBoxscoreAsync(string fixtureFileName, string? snapshotKey = null)
    {
        var payload = BoxscorePayload.Parse(await ReadFixtureAsync(fixtureFileName));

        // With the host's own logger and its own quarantine switch, not the null defaults:
        // what this ingestor logs — a quarantine arriving, a quarantine lifting — is
        // behaviour, and a test can only assert on it if the lines reach ServerLogCapture
        // and the pings reach the registered switch like they do in production.
        await IngestAsync((db, services) =>
            new BoxscoreIngestor(
                    db,
                    services.GetRequiredService<ILogger<BoxscoreIngestor>>(),
                    services.GetService<IQuarantineSwitch>())
                .IngestAsync(payload, snapshotKey ?? FixtureKey(fixtureFileName)));
    }

    /// <summary>
    /// Ingests one archived page of the activity endpoint via the real ingestor. Takes the
    /// body rather than a fixture name, unlike its neighbours: a page is what capture
    /// wrote, so tests slice and re-envelope real lists to make the pages and the empty
    /// bodies the provider actually serves.
    /// </summary>
    /// <param name="snapshotKey">
    /// Required here, not optional as on <see cref="IngestGamesIndexAsync"/>: the key is
    /// what names the game, there being nothing in an empty envelope to ask.
    /// </param>
    public async Task IngestTrackingActivityAsync(string json, string snapshotKey)
    {
        var payload = TrackingActivityPayload.Parse(json, snapshotKey);

        await IngestAsync((db, services) =>
            new BoxscoreIngestor(db, services.GetRequiredService<ILogger<BoxscoreIngestor>>())
                .IngestTrackingActivitiesAsync(payload, snapshotKey));
    }

    /// <summary>Ingests an archived standings payload from Fixtures/ via the real ingestor.</summary>
    /// <param name="snapshotKey">As on <see cref="IngestGamesIndexAsync"/>.</param>
    /// <returns>Teams written, or zero if the snapshot was superseded by what is stored.</returns>
    public async Task<int> IngestStandingsAsync(string fixtureFileName, string? snapshotKey = null)
    {
        var payload = StandingsPayload.Parse(await ReadFixtureAsync(fixtureFileName));

        var written = 0;
        await IngestAsync(async db => written = await new StandingsIngestor(db)
            .IngestAsync(payload, snapshotKey ?? FixtureKey(fixtureFileName)));
        return written;
    }

    /// <summary>
    /// Applies an archived page of the league's player directory via the real ingestor.
    /// It takes no snapshot key: the records decorate players rather than replacing a
    /// game's rows wholesale, so there is nothing game-scoped to stamp (CONTEXT.md,
    /// "Provenance"; issue #64).
    /// </summary>
    public async Task IngestPlayerDirectoryAsync(string fixtureFileName)
    {
        var payload = PlayerDirectoryPayload.Parse(await ReadFixtureAsync(fixtureFileName));

        await IngestAsync(db => new PlayerDirectoryIngestor(db).IngestAsync(payload));
    }

    /// <summary>
    /// Applies the league's venue, team and game records via the real ingestors, in the
    /// order ingest reads them — a game record names a venue and two teams, so those have
    /// to be in the database for its join to land. Takes no snapshot key, for the same
    /// reason as the player directory above.
    /// </summary>
    public async Task IngestLeagueRecordsAsync(
        string venuesFixture, string teamsFixture, string gamesFixture)
    {
        var venues = LeagueVenuePayload.Parse(await ReadFixtureAsync(venuesFixture));
        var teams = LeagueTeamPayload.Parse(await ReadFixtureAsync(teamsFixture));
        var games = LeagueGamePayload.Parse(await ReadFixtureAsync(gamesFixture));

        await IngestAsync(db => new LeagueVenueIngestor(db).IngestAsync(venues));
        await IngestAsync(db => new LeagueTeamIngestor(db).IngestAsync(teams));
        await IngestAsync(db => new LeagueGameIngestor(db).IngestAsync(games));
    }

    /// <summary>
    /// Provenance for a payload that came from Fixtures/ rather than the Archive.
    /// Deliberately not archive-shaped: the ingestors require a key so no caller can
    /// write rows it can't account for, and this shortcut is a caller that genuinely
    /// has no archive key — saying so beats minting a plausible-looking fake that a
    /// later test might mistake for the real layout (ADR-0003).
    /// </summary>
    private static string FixtureKey(string fixtureFileName) => $"fixture://{fixtureFileName}";

    /// <summary>
    /// Runs a read against the running site's database, for asserting rows no page
    /// shows — tracking activities are stored for a later consumer, not rendered.
    /// </summary>
    public async Task<T> QueryAsync<T>(Func<WpblDbContext, Task<T>> query)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<WpblDbContext>());
    }

    /// <summary>
    /// Stages a write against the running site's database, then bumps the data version and
    /// saves — for putting a row into a state no captured fixture produces. The bump is
    /// the point: pages are output-cached on that version, so a mutation without one is
    /// invisible to every later assertion. Stage the change and leave the saving to this.
    /// </summary>
    public Task ExecuteAsync(Func<WpblDbContext, Task> write) =>
        IngestAsync(async db =>
        {
            await write(db);
            await DataVersions.BumpIfChangedAsync(db, CancellationToken.None);
            await db.SaveChangesAsync();
        });

    /// <summary>
    /// The rest of the regular season played out: every game of it final, which is what
    /// makes the standings' last reading their final one. Staged rather than ingested
    /// because no captured snapshot has it — the archive's latest games index is the
    /// fourth of September, with the last three fixtures still to come.
    /// </summary>
    /// <param name="forgetTheBoundary">
    /// Also clears the recorded end of the regular season of every season it played out,
    /// in the same write, for a test about a season nobody has read that end for.
    /// </param>
    public Task PlayOutTheRegularSeasonAsync(bool forgetTheBoundary = false) =>
        ExecuteAsync(async db =>
        {
            var games = await db.Games.Where(g => g.Phase == GamePhase.RegularSeason).ToListAsync();
            foreach (var game in games)
                game.Status = "Final";

            if (forgetTheBoundary)
            {
                var seasonIds = games.Select(g => g.SeasonId).Distinct().ToList();
                foreach (var season in await db.Seasons.Where(s => seasonIds.Contains(s.Id)).ToListAsync())
                    season.RegularSeasonEnd = null;
            }
        });

    /// <summary>
    /// Runs an ingestor against the running site's own database registration, rather than
    /// a second one opened alongside it: connections pooled outside the host outlive it,
    /// and the container every test shares has a connection limit (issue #56).
    /// </summary>
    private Task IngestAsync(Func<WpblDbContext, Task> ingest) =>
        IngestAsync((db, _) => ingest(db));

    private async Task IngestAsync(Func<WpblDbContext, IServiceProvider, Task> ingest)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await ingest(scope.ServiceProvider.GetRequiredService<WpblDbContext>(), scope.ServiceProvider);
    }

    private static Task<string> ReadFixtureAsync(string fixtureFileName) =>
        File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureFileName));

    /// <summary>
    /// Takes this site's database away for good, while it is running: the outage a page
    /// cannot query through and a reader arrives in the middle of.
    /// </summary>
    /// <remarks>
    /// Dropped rather than paused, and <c>WITH (FORCE)</c> so that the connections the
    /// running host has already pooled go with it — a test that only closed the pool would
    /// be arranging a reconnect, and the host would simply open a fresh connection to a
    /// database that was still there. Nothing recovers from this, so the harness is single
    /// use afterwards: the ingest job will log its own failures for as long as the test
    /// runs, which is the truthful shape of the outage rather than noise to suppress.
    /// </remarks>
    public async Task TakeTheDatabaseAwayAsync()
    {
        var target = new NpgsqlConnectionStringBuilder(_connectionString);

        // The maintenance database on the same container: a session cannot drop the
        // database it is connected to. Unpooled for PostgresFixture's reason — this
        // connection is used once, and the container's limit is shared with every test.
        await using var connection = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(_connectionString)
            {
                Database = "postgres",
                Pooling = false,
            }.ConnectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(
            $"DROP DATABASE \"{target.Database}\" WITH (FORCE)", connection);
        await command.ExecuteNonQueryAsync();

        PostgresFixture.ClosePooledConnections(_connectionString);
    }

    public Task<string> GetHomePageAsync() => GetPageAsync("/");

    /// <param name="headers">
    /// Request headers, for tests about what the site makes of them — the proxy's
    /// <c>X-Forwarded-*</c> being the reason this exists.
    /// </param>
    public async Task<string> GetPageAsync(string path, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        foreach (var (name, value) in headers)
            request.Headers.Add(name, value);

        var response = await _client.SendAsync(request);
        return await ReadBodyOrThrowAsync(response, path);
    }

    /// <summary>
    /// The response body, or a failure that says why there isn't one. A page that throws
    /// arrives here as a bare 500 with the throw already handled, so the message quotes
    /// the errors the site logged and the body it answered with — the difference between
    /// a diagnosable failure and a status code (issue #56).
    /// </summary>
    private async Task<string> ReadBodyOrThrowAsync(HttpResponseMessage response, string path)
    {
        var body = await response.Content.ReadAsStringAsync();
        if (response.IsSuccessStatusCode)
            return body;

        // Every error since the site started, not only this request's: which one explains
        // the failure is the reader's call, and the alternative is quoting none of them.
        var errors = _logs.Lines;
        var serverSide = errors.Count == 0
            ? "The site has logged no errors since it started."
            : string.Join(Environment.NewLine + Environment.NewLine, errors);

        throw new HttpRequestException(
            $"GET {path} returned {(int)response.StatusCode} ({response.ReasonPhrase}).{Environment.NewLine}" +
            $"{Environment.NewLine}{serverSide}{Environment.NewLine}" +
            $"{Environment.NewLine}Body: {Truncate(body)}",
            inner: null,
            response.StatusCode);
    }

    /// <summary>Enough of an error page to recognise it, without a screenful of markup.</summary>
    private static string Truncate(string body) =>
        body.Length <= 2000 ? body : body[..2000] + $"… ({body.Length} characters)";

    public Task<HttpResponseMessage> GetAsync(string path) => _client.GetAsync(path);

    /// <summary>
    /// The response to a GET with the redirect left unfollowed — the status code and the
    /// <c>Location</c> it answered with, rather than whatever is at the other end. The
    /// default client follows redirects, which would hide a permanent one entirely
    /// (issue #16).
    /// </summary>
    public async Task<HttpResponseMessage> GetWithoutRedirectsAsync(string path)
    {
        using var client = _factory.CreateClient(
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        return await client.GetAsync(path);
    }

    /// <summary>A bodiless probe of a path: the response to <c>HEAD</c>, headers and all.</summary>
    public async Task<HttpResponseMessage> HeadAsync(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, path);
        return await _client.SendAsync(request);
    }

    /// <summary>
    /// The response to a <c>HEAD</c> with the redirect left unfollowed, as
    /// <see cref="GetWithoutRedirectsAsync"/> is for a <c>GET</c>: a crawler probing an old
    /// URL is asking where it went, and the default client answers that question for it.
    /// </summary>
    public async Task<HttpResponseMessage> HeadWithoutRedirectsAsync(string path)
    {
        using var client = _factory.CreateClient(
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(HttpMethod.Head, path);
        return await client.SendAsync(request);
    }

    /// <summary>
    /// Every same-origin asset a page tells the browser to fetch: <c>link</c> hrefs and
    /// <c>script</c> srcs, in document order, deduplicated.
    /// </summary>
    /// <remarks>
    /// Discovered from the rendered markup rather than listed here, so an asset added later
    /// is covered without anyone remembering to add it. Only root-relative URLs are returned:
    /// the canonical link and the Open Graph URLs are absolute and are not assets, and an
    /// external one is not ours to hold to a status code.
    /// </remarks>
    public async Task<IReadOnlyList<string>> GetSubresourceUrlsAsync(string path)
    {
        var html = await GetPageAsync(path);
        return Regex.Matches(html, """"<(?:link|script)[^>]*\s(?:href|src)="(/[^"]+)"""")
            .Select(match => match.Groups[1].Value)
            .Distinct()
            .ToList();
    }

    /// <summary>A stylesheet as served: the href the page linked and the resolved CSS text.</summary>
    public sealed record Stylesheet(string Href, string Body);

    /// <summary>
    /// Fetches a page, discovers its stylesheet links from the rendered markup, and
    /// returns the resolved bodies. Discovering the list from the page rather than
    /// hardcoding it means a stylesheet added later cannot escape the policy tests.
    /// </summary>
    public async Task<IReadOnlyList<Stylesheet>> GetStylesheetsAsync(string path)
    {
        var html = await GetPageAsync(path);
        var hrefs = Regex.Matches(html, """<link[^>]*rel="stylesheet"[^>]*>""")
            .Select(link => Regex.Match(link.Value, "href=\"([^\"]+)\"").Groups[1].Value)
            .ToList();

        var stylesheets = new List<Stylesheet>();
        foreach (var href in hrefs)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, href);
            // MapStaticAssets negotiates precompressed responses; ask for identity so
            // assertions run over CSS text rather than brotli bytes.
            request.Headers.AcceptEncoding.ParseAdd("identity");
            var response = await _client.SendAsync(request);
            stylesheets.Add(new Stylesheet(href, await ReadBodyOrThrowAsync(response, href)));
        }
        return stylesheets;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        // Disposing the host does not close what Npgsql pooled behind it, and the
        // container these are all pooled against has a connection limit.
        PostgresFixture.ClosePooledConnections(_connectionString);
        Directory.Delete(ArchiveRoot, recursive: true);
    }
}
