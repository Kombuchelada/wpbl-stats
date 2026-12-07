using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace WpblStats.Tests.Harness;

/// <summary>One ping a check received.</summary>
/// <param name="Type"><c>success</c>, <c>start</c> or <c>fail</c>, by the URL it arrived at.</param>
/// <param name="Body">What the caller POSTed.</param>
/// <param name="Check">
/// Which check was pinged, by uuid. Defaulted so a caller with one switch can go on
/// ignoring it; a caller with two — <c>scripts/reconciliation-check.sh</c> — cannot, since
/// its whole design is that a finding on one switch must not land on the other.
/// </param>
public sealed record RecordedPing(string Type, string Body, string Check = "");

/// <summary>
/// A local stand-in for healthchecks.io, so the shell scripts that ping it can be tested
/// against it rather than against a hosted service. The ping URLs it hands out are
/// served here, where production has them on a second host.
/// </summary>
public sealed class FakeHealthchecks : IAsyncDisposable
{
    private readonly WebApplication _app;

    private FakeHealthchecks(WebApplication app) => _app = app;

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

    /// <summary>Every ping sent to a ping URL, in order.</summary>
    public ConcurrentQueue<RecordedPing> Alerts { get; } = new();

    public string BaseUrl { get; private set; } = "";

    public static async Task<FakeHealthchecks> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var app = builder.Build();

        var service = new FakeHealthchecks(app);

        // The ping endpoints, which live on a different host in production
        // (hc-ping.com). A ping to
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
        uuid == SweepUuid || uuid == UnattributedUuid || uuid == VaultUuid;

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
