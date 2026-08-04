using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    private SiteHarness(string connectionString, string archiveRoot, Action<IServiceCollection>? configureServices)
    {
        _connectionString = connectionString;
        _configureServices = configureServices;
        ArchiveRoot = archiveRoot;
    }

    /// <summary>The archive directory this site ingests from — empty until seeded.</summary>
    public string ArchiveRoot { get; }

    /// <param name="configureServices">
    /// Overrides registrations in the running site, for tests that need to inject a fault
    /// (a failing <c>IArchiveStore</c>, say) rather than arrange one through the archive.
    /// </param>
    public static async Task<SiteHarness> StartAsync(
        PostgresFixture postgres, Action<IServiceCollection>? configureServices = null)
    {
        var harness = new SiteHarness(
            await postgres.CreateDatabaseAsync(),
            Directory.CreateTempSubdirectory("wpbl-archive-").FullName,
            configureServices);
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
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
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
    /// Fetches a page until it satisfies the condition, or fails after 30 seconds. Ingest
    /// runs on its own clock, so "the archive now holds this" and "the page now shows it"
    /// are separated by a poll.
    /// </summary>
    public async Task<string> WaitForPageAsync(string path, Func<string, bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var html = await GetPageAsync(path);
            if (condition(html))
                return html;

            Assert.True(DateTime.UtcNow < deadline,
                $"{path} did not satisfy the condition within 30 seconds");
            await Task.Delay(250);
        }
    }

    /// <summary>Ingests an archived games-index payload from Fixtures/ via the real ingestor.</summary>
    public async Task IngestGamesIndexAsync(string fixtureFileName)
    {
        var payload = GamesIndexPayload.Parse(await ReadFixtureAsync(fixtureFileName));

        await using var db = CreateDbContext();
        await new GamesIndexIngestor(db).IngestAsync(payload);
    }

    /// <summary>Ingests an archived boxscore payload from Fixtures/ via the real ingestor.</summary>
    public async Task IngestBoxscoreAsync(string fixtureFileName)
    {
        var payload = BoxscorePayload.Parse(await ReadFixtureAsync(fixtureFileName));

        await using var db = CreateDbContext();
        await new BoxscoreIngestor(db).IngestAsync(payload);
    }

    private static Task<string> ReadFixtureAsync(string fixtureFileName) =>
        File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureFileName));

    private WpblDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<WpblDbContext>().UseNpgsql(_connectionString).Options);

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
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    public Task<HttpResponseMessage> GetAsync(string path) => _client.GetAsync(path);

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
            response.EnsureSuccessStatusCode();
            stylesheets.Add(new Stylesheet(href, await response.Content.ReadAsStringAsync()));
        }
        return stylesheets;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        Directory.Delete(ArchiveRoot, recursive: true);
    }
}
