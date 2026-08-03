using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Presto;
using WpblStats.Data;

namespace WpblStats.Tests.Harness;

/// <summary>
/// The seam-1 harness: real Postgres (from <see cref="PostgresFixture"/>), real archived
/// payloads ingested through the real ingestor, pages served through the test host.
/// </summary>
public sealed class SiteHarness : IAsyncDisposable
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;
    private readonly string _connectionString;

    private SiteHarness(WebApplicationFactory<Program> factory, HttpClient client, string connectionString)
    {
        _factory = factory;
        _client = client;
        _connectionString = connectionString;
    }

    public static async Task<SiteHarness> StartAsync(PostgresFixture postgres)
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:wpbl", connectionString);
        });

        // Creating the client boots the app, which applies migrations on startup.
        var client = factory.CreateClient();

        return new SiteHarness(factory, client, connectionString);
    }

    /// <summary>Ingests an archived games-index payload from Fixtures/ via the real ingestor.</summary>
    public async Task IngestGamesIndexAsync(string fixtureFileName)
    {
        var json = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureFileName));
        var payload = GamesIndexPayload.Parse(json);

        var options = new DbContextOptionsBuilder<WpblDbContext>().UseNpgsql(_connectionString).Options;
        await using var db = new WpblDbContext(options);
        await new GamesIndexIngestor(db).IngestAsync(payload);
    }

    public async Task<string> GetHomePageAsync()
    {
        var response = await _client.GetAsync("/");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }
}
