using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using WpblStats.Tests.Harness;
using WpblStats.Web;
using WpblStats.Web.Freshness;

namespace WpblStats.Tests;

/// <summary>
/// The nightly record of which page is on which freshness tier (#119): the one thing that
/// can answer, after the fact, what a longer TTL would have served stale (#120).
/// </summary>
/// <remarks>
/// Two properties carry the whole ticket and both are asserted here rather than left to a
/// deploy to demonstrate. The site does not serve it — the tiering scheme stays out of
/// every reader's view, which is also why there is no response header (ADR-0007,
/// deploy/Caddyfile's <c>resp_headers delete</c>). And the paths are the sitemap's paths,
/// from the same code: two lists would drift, and the day they drifted the snapshot would
/// silently stop covering a page type.
/// </remarks>
[Collection(PostgresCollection.Name)]
public sealed class FreshnessSnapshotTests(PostgresFixture postgres)
{
    [Fact]
    public async Task TheSite_DoesNotServeTheSnapshotAtAll()
    {
        // The default harness is the site: requests arrive on no admin port, which is
        // exactly the position Caddy's reverse_proxy is in.
        await using var site = await SampleSite.StartAsync(postgres);

        var response = await site.GetAsync(AdminListener.PageFreshnessPath);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task TheSnapshot_CoversExactlyTheSitemapsPaths()
    {
        await using var site = await SampleSite.StartAsync(postgres, configureServices: ArrivesOnTheAdminListener);

        var rows = await SnapshotAsync(site);
        var sitemap = await site.GetPageAsync("/sitemap.xml");

        var advertised = Regex.Matches(sitemap, "<loc>http://localhost([^<]*)</loc>")
            .Select(match => match.Groups[1].Value)
            .Order()
            .ToList();

        Assert.NotEmpty(advertised);
        Assert.Equal(advertised, rows.Select(row => row.Path).Order().ToList());
    }

    [Fact]
    public async Task EveryRow_CarriesTheTierPageFreshnessDeclaresForThatPath()
    {
        await using var site = await SampleSite.StartAsync(postgres, configureServices: ArrivesOnTheAdminListener);

        var rows = await SnapshotAsync(site);

        foreach (var row in rows)
        {
            var freshness = await site.QueryAsync(db =>
                new PageFreshnessSource(db).ForAsync(row.Path, CancellationToken.None));

            Assert.NotNull(freshness);
            Assert.Equal(freshness!.Value.Tier.ToString(), row.Tier);
        }

        // The sample site is mid-season with unplayed games, so every page draws on
        // something still to come — except /about, which only a deploy changes. A snapshot
        // where those two are not distinguished is one nothing can be measured from.
        Assert.Equal(nameof(FreshnessTier.Copy), rows.Single(row => row.Path == "/about").Tier);
        Assert.Equal(nameof(FreshnessTier.Live), rows.Single(row => row.Path == "/").Tier);
    }

    /// <summary>
    /// The store keys a day-file by the date its rows carry (deploy/ANALYTICS.md), so the
    /// date is the response's to state rather than the puller's to assume — a job running
    /// either side of midnight UTC would otherwise file a snapshot under the wrong day.
    /// </summary>
    [Fact]
    public async Task EveryRow_IsStampedWithTheUtcDayItWasTaken()
    {
        await using var site = await SampleSite.StartAsync(postgres, configureServices: ArrivesOnTheAdminListener);

        var response = await site.GetAsync(AdminListener.PageFreshnessPath);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);
        // One JSON object per line and a trailing newline: the puller gzips this verbatim
        // and DuckDB reads it with format='newline_delimited'.
        Assert.EndsWith("\n", body);

        var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        Assert.All(Rows(body), row => Assert.Equal(today, row.Date));
    }

    /// <summary>
    /// Sorted by path, so re-reading a day that has not changed produces the same bytes and
    /// a diff between two nights is the tier changes and nothing else.
    /// </summary>
    [Fact]
    public async Task TheRows_ComeBackInPathOrder()
    {
        await using var site = await SampleSite.StartAsync(postgres, configureServices: ArrivesOnTheAdminListener);

        var rows = await SnapshotAsync(site);

        Assert.Equal(rows.Select(row => row.Path).Order(StringComparer.Ordinal), rows.Select(row => row.Path));
    }

    private static async Task<IReadOnlyList<SnapshotRow>> SnapshotAsync(SiteHarness site) =>
        Rows(await site.GetPageAsync(AdminListener.PageFreshnessPath));

    private static IReadOnlyList<SnapshotRow> Rows(string body) =>
        [.. body.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<SnapshotRow>(line, JsonSerializerOptions.Web)!)];

    private sealed record SnapshotRow(string Date, string Path, string Tier);

    /// <summary>
    /// Makes every request to the harness arrive as one on the admin listener does in
    /// production — the second Kestrel binding, which Caddy does not proxy and no port on
    /// the box publishes to anything but loopback. The test host serves over no socket at
    /// all, so the port a request arrived on is the one thing it cannot reproduce.
    /// </summary>
    private static void ArrivesOnTheAdminListener(IServiceCollection services) =>
        services.AddSingleton<IStartupFilter>(new AdminListenerFilter(AdminListener.DefaultPort));

    private sealed class AdminListenerFilter(int port) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use((context, proceed) =>
                {
                    context.Connection.LocalPort = port;
                    return proceed(context);
                });
                next(app);
            };
    }
}
