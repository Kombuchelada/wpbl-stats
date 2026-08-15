using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace WpblStats.Tests.Harness;

/// <summary>One ping healthchecks.io has recorded for a check, as its API reports it.</summary>
/// <param name="Type">
/// <c>success</c> for a ping at the root URL, <c>fail</c> for one at <c>/fail</c> — the
/// only two <see cref="WpblStats.Data.QuarantineSwitch"/> ever sends.
/// </param>
/// <param name="Body">What the switch POSTed, which is what the API serves back.</param>
public sealed record RecordedPing(string Type, string Body);

/// <summary>
/// A local stand-in for the healthchecks.io management API, so
/// <c>scripts/quarantine-watch.sh</c> can be tested against the three endpoints it reads
/// rather than against a hosted service and a real API key. The routes and the response
/// shapes are v3's: <c>/checks/</c>, <c>/checks/{uuid}/pings/</c> and
/// <c>/checks/{uuid}/pings/{n}/body</c>.
///
/// <para>
/// Pings are numbered from 1 in the order they are added and served newest-first, which is
/// the order the real API uses and the one the poller's "what is the latest ping" question
/// depends on.
/// </para>
/// </summary>
public sealed class FakeHealthchecks : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly List<RecordedPing> _pings = [];

    private FakeHealthchecks(WebApplication app) => _app = app;

    /// <summary>The check the poller looks for by name.</summary>
    public string CheckName { get; set; } = "wpbl quarantine";

    public string Uuid { get; } = "3f1f1b7a-0000-4000-8000-0000000000aa";

    /// <summary>Every API key offered, so a test can assert the poller authenticates.</summary>
    public ConcurrentQueue<string> ApiKeys { get; } = new();

    /// <summary>Where the poller should point its <c>QUARANTINE_WATCH_API_BASE</c>.</summary>
    public string ApiBase => BaseUrl + "/api/v3";

    public string BaseUrl { get; private set; } = "";

    /// <summary>Records a ping, the way the switch pinging the real service would.</summary>
    public void Ping(string type, string body)
    {
        lock (_pings)
            _pings.Add(new RecordedPing(type, body));
    }

    /// <summary>A <c>/fail</c> ping whose body names games, in the switch's own format.</summary>
    public void Fail(params (string GameId, string Cause)[] games)
    {
        var lines = games.Select(g => $"{g.GameId} — {g.Cause} https://wpblstats.com/games/{g.GameId}");
        var count = games.Length == 1 ? "1 game is" : $"{games.Length} games are";
        Ping("fail", $"""
                      {count} holding stat lines back from season totals and leaderboards:

                      {string.Join("\n", lines)}

                      See https://wpblstats.com/quarantine
                      """);
    }

    /// <summary>The green ping a game reconciling sends.</summary>
    public void Clear() => Ping("success", "No quarantined games.");

    /// <summary>The green half of a re-arm, which resolves nothing and says so.</summary>
    public void ReArm(int count) => Ping(
        "success",
        $"Clearing to report a new quarantine — {count} games are now holding stat lines back, " +
        "and the alert that follows this one names them. Nothing has been resolved.");

    public static async Task<FakeHealthchecks> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var app = builder.Build();

        var service = new FakeHealthchecks(app);

        app.Use(async (context, next) =>
        {
            service.ApiKeys.Enqueue(context.Request.Headers["X-Api-Key"].ToString());
            await next();
        });

        app.MapGet("/api/v3/checks/", () => Results.Json(new
        {
            checks = new[]
            {
                new { name = "wpbl capture", uuid = "11111111-0000-4000-8000-000000000001", status = "up" },
                new { name = service.CheckName, uuid = service.Uuid, status = "down" },
            },
        }));

        app.MapGet("/api/v3/checks/{uuid}/pings/", (string uuid) =>
        {
            if (uuid != service.Uuid)
                return Results.NotFound();

            lock (service._pings)
            {
                var pings = service._pings
                    .Select((ping, index) => new
                    {
                        type = ping.Type,
                        n = index + 1,
                        date = DateTimeOffset.UtcNow.AddMinutes(index - service._pings.Count),
                    })
                    .Reverse();
                return Results.Json(new { pings });
            }
        });

        app.MapGet("/api/v3/checks/{uuid}/pings/{n:int}/body", (string uuid, int n) =>
        {
            lock (service._pings)
            {
                if (uuid != service.Uuid || n < 1 || n > service._pings.Count)
                    return Results.NotFound();

                return Results.Text(service._pings[n - 1].Body);
            }
        });

        await app.StartAsync();
        service.BaseUrl = app.Urls.First();
        return service;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
