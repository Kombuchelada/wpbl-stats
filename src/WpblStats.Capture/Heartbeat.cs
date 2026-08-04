using Microsoft.Extensions.Logging;

namespace WpblStats.Capture;

/// <summary>
/// The dead-man's switch. Capture's whole failure story is "nobody notices" — a dead
/// process, a wedged socket, a failed sync, and a full disk all look identical from the
/// outside — so a successful write/sync cycle reports in, and the absence of that report
/// is the alert (ADR-0003).
/// </summary>
public sealed class Heartbeat(HttpClient http, CaptureOptions options, ILogger<Heartbeat> logger)
{
    public async Task PingAsync(CancellationToken cancellationToken)
    {
        if (options.HeartbeatUrl is not { Length: > 0 } url)
            return;

        try
        {
            using var response = await http.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
                logger.LogWarning("Heartbeat ping returned HTTP {Status}", (int)response.StatusCode);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // A missed ping is a false alarm, not a lost frame: never let the monitoring
            // path interrupt the capturing one.
            logger.LogWarning(ex, "Heartbeat ping failed");
        }
    }
}
