using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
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
/// <param name="Check">
/// Which check was pinged, by uuid. Defaulted so a caller with one switch can go on
/// ignoring it; a caller with two — <c>scripts/reconciliation-check.sh</c> — cannot, since
/// its whole design is that a finding on one switch must not land on the other.
/// </param>
public sealed record RecordedPing(string Type, string Body, string Check = "");

/// <summary>
/// A check as <c>POST /api/v3/checks/</c> was asked to create it. <paramref name="Channels"/>
/// is the field that decides whether anyone hears it: a check created through the API
/// without it is assigned to no integrations at all.
/// </summary>
public sealed record CreatedCheck(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("channels")] string? Channels,
    [property: JsonPropertyName("timeout")] int Timeout,
    [property: JsonPropertyName("grace")] int Grace,
    [property: JsonPropertyName("unique")] string[]? Unique);

/// <summary>
/// A local stand-in for healthchecks.io, so the two shell scripts that talk to it —
/// <c>scripts/quarantine-watch.sh</c>, which reads the switch, and
/// <c>scripts/quarantine-stall-alert.sh</c>, which raises one — can be tested against it
/// rather than against a hosted service and a real API key. The routes and the response
/// shapes are v3's: <c>/checks/</c> for reading and for the upsert, then
/// <c>/checks/{uuid}/pings/</c> and <c>/checks/{uuid}/pings/{n}/body</c>. The ping URLs it
/// hands out are served here too, where production has them on a second host.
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

    /// <summary>The check <c>scripts/quarantine-stall-alert.sh</c> creates for itself.</summary>
    public string StallUuid { get; } = "3f1f1b7a-0000-4000-8000-0000000000bb";

    /// <summary>
    /// The nightly sweep's own switch, <c>wpbl reconciliation</c> — the one carrying the
    /// "past the watch window" finding.
    /// </summary>
    public string SweepUuid { get; } = "3f1f1b7a-0000-4000-8000-0000000000cc";

    /// <summary>
    /// The second switch the sweep pings, <c>wpbl unattributed disagreement</c>. Separate
    /// from <see cref="SweepUuid"/> on purpose; the decision is written down in
    /// <c>scripts/reconciliation-check.sh</c> and <c>deploy/MONITORING.md</c>.
    /// </summary>
    public string UnattributedUuid { get; } = "3f1f1b7a-0000-4000-8000-0000000000dd";

    /// <summary>
    /// The switch <c>scripts/vault-push.sh</c> reports to — <em>wpbl vault-push</em>, the
    /// nightly off-site copy of everything Homelab-only (ADR-0009). It reports only on
    /// silence, so what its tests assert is which ping arrived and, more to the point, that
    /// a success one did not.
    /// </summary>
    public string VaultUuid { get; } = "3f1f1b7a-0000-4000-8000-0000000000ee";

    /// <summary>The ping URL a switch is configured with, as healthchecks.io hands it out.</summary>
    public string PingUrl(string uuid) => $"{BaseUrl}/ping/{uuid}";

    /// <summary>Every check the caller asked the management API to create.</summary>
    public ConcurrentQueue<CreatedCheck> Created { get; } = new();

    /// <summary>Every ping sent to a ping URL, in order.</summary>
    public ConcurrentQueue<RecordedPing> Alerts { get; } = new();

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

    /// <summary>
    /// A <c>/fail</c> ping whose body names games, in the switch's own format — kept in
    /// step with <c>QuarantineSwitch.Body</c> by hand, because what the poller parses is
    /// the body and not the class. The parsing rests on one thing: a game's line is the
    /// only one carrying <c>" — "</c>.
    /// </summary>
    public void Fail(params (string GameId, string Cause)[] games)
    {
        var lines = games.Select(g => $"{g.GameId} — {g.Cause} https://wpblstats.com/games/{g.GameId}");
        var count = games.Length == 1 ? "1 game disagrees" : $"{games.Length} games disagree";
        Ping("fail", $"""
                      {count} with the official box score for a reason that may be this site's
                      reading rather than the league's. The lines involved publish the league's own
                      figures meanwhile, so nothing is missing from the site; what is open is
                      whether this site misread the play-by-play:

                      {string.Join("\n", lines)}

                      See https://wpblstats.com/quarantine
                      """);
    }

    /// <summary>The green ping a game reconciling sends.</summary>
    public void Clear() => Ping("success", "No game disagrees for a reason that may be this site's.");

    /// <summary>
    /// The green half of a re-arm, which resolves nothing and says so. Its first six words
    /// are what the poller matches on, so they are the one part of this that is a protocol.
    /// </summary>
    public void ReArm(int count) => Ping(
        "success",
        $"Clearing to report a new quarantine — {count} games now disagree for a reason that " +
        "may be this site's, and the alert that follows this one names them. Nothing has been " +
        "resolved.");

    public static async Task<FakeHealthchecks> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var app = builder.Build();

        var service = new FakeHealthchecks(app);

        app.Use(async (context, next) =>
        {
            // Only the management API is authenticated. A ping URL is its own
            // credential and carries no key, so counting those here would make
            // "every request was authenticated" false for a caller that did
            // nothing wrong.
            if (context.Request.Path.StartsWithSegments("/api"))
                service.ApiKeys.Enqueue(context.Request.Headers["X-Api-Key"].ToString());
            await next();
        });

        // The upsert scripts/quarantine-stall-alert.sh stands its own switch up with.
        app.MapPost("/api/v3/checks/", async (HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body);
            var created = System.Text.Json.JsonSerializer.Deserialize<CreatedCheck>(await reader.ReadToEndAsync())!;
            service.Created.Enqueue(created);
            return Results.Json(new
            {
                name = created.Name,
                uuid = service.StallUuid,
                ping_url = $"{service.BaseUrl}/ping/{service.StallUuid}",
            });
        });

        // The ping endpoints, which live on a different host in production
        // (hc-ping.com) and are reached only through the ping_url above. A ping to
        // any other uuid 404s rather than being recorded: a caller that raised the
        // wrong check would otherwise look, here, exactly like one that raised the
        // right one.
        app.MapMethods("/ping/{uuid}", ["GET", "POST"], async (string uuid, HttpRequest request) =>
        {
            if (!service.Pingable(uuid))
                return Results.NotFound();

            service.Alerts.Enqueue(new RecordedPing("success", await Body(request), uuid));
            return Results.Text("OK");
        });

        // `/start` is a run-in-progress marker rather than a status, so nothing asserts on
        // it — but it has to be answered, or a script that opens with one records a failed
        // ping in its log every night for a run that went perfectly.
        app.MapMethods("/ping/{uuid}/start", ["GET", "POST"], async (string uuid, HttpRequest request) =>
        {
            if (!service.Pingable(uuid))
                return Results.NotFound();

            service.Alerts.Enqueue(new RecordedPing("start", await Body(request), uuid));
            return Results.Text("OK");
        });

        app.MapMethods("/ping/{uuid}/fail", ["GET", "POST"], async (string uuid, HttpRequest request) =>
        {
            if (!service.Pingable(uuid))
                return Results.NotFound();

            service.Alerts.Enqueue(new RecordedPing("fail", await Body(request), uuid));
            return Results.Text("OK");
        });

        static async Task<string> Body(HttpRequest request)
        {
            using var reader = new StreamReader(request.Body);
            return await reader.ReadToEndAsync();
        }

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

    /// <summary>
    /// Whether this uuid is one of the checks this stand-in serves. A ping to any other
    /// 404s rather than being recorded: a caller that raised the wrong check would
    /// otherwise look, here, exactly like one that raised the right one.
    /// </summary>
    private bool Pingable(string uuid) =>
        uuid == StallUuid || uuid == SweepUuid || uuid == UnattributedUuid || uuid == VaultUuid;

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
