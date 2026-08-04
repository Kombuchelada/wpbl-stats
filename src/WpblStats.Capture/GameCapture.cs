using System.Net.WebSockets;
using System.Text;
using Microsoft.Extensions.Logging;

namespace WpblStats.Capture;

/// <summary>
/// One game's capture: a websocket held open until told to stop, reconnecting through
/// whatever drops it, alongside a periodic REST boxscore snapshot as belt and braces.
/// Every frame is written before anything looks at it.
/// </summary>
public sealed class GameCapture(
    string gameId,
    PrestoFeed feed,
    WorkingCopy workingCopy,
    CaptureOptions options,
    ILogger logger)
{
    private int _frames;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var snapshots = SnapshotLoopAsync(cancellationToken);
        try
        {
            await SocketLoopAsync(cancellationToken);
        }
        finally
        {
            // Mark the session boundary even on shutdown, so a reader can tell "capture
            // ended here" apart from "the feed went quiet".
            Record(FrameEnvelope.ForConnection(gameId, DateTimeOffset.UtcNow, "close",
                ("frames", _frames.ToString())));
            // Safe to await: the snapshot loop contains its own failures, so the only way
            // it ends is the same cancellation that ended the socket loop.
            await snapshots;
        }
    }

    private async Task SocketLoopAsync(CancellationToken cancellationToken)
    {
        var backoff = TimeSpan.FromSeconds(options.ReconnectSeconds);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var socket = await feed.ConnectAsync(gameId, cancellationToken);
                logger.LogInformation("[{GameId}] connected", gameId);
                Record(FrameEnvelope.ForConnection(gameId, DateTimeOffset.UtcNow, "open",
                    ("url", feed.WebSocketUri(gameId).ToString())));
                backoff = TimeSpan.FromSeconds(options.ReconnectSeconds);

                await ReceiveUntilClosedAsync(socket, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // The drop itself goes in the Archive: the gap between this line and the
                // next "open" is exactly what capture did not hear, and nothing
                // downstream may have to infer it.
                Record(FrameEnvelope.ForConnection(gameId, DateTimeOffset.UtcNow, "error",
                    ("detail", $"{ex.GetType().Name}: {ex.Message}")));
                logger.LogWarning("[{GameId}] socket dropped ({Error}) — retry in {Backoff}",
                    gameId, ex.GetType().Name, backoff);
            }

            if (cancellationToken.IsCancellationRequested)
                break;

            await Delay(backoff, cancellationToken);
            backoff = TimeSpan.FromSeconds(
                Math.Min(backoff.TotalSeconds * 2, options.MaxReconnectSeconds));
        }

        logger.LogInformation("[{GameId}] stopped after {Frames} frames", gameId, _frames);
    }

    /// <summary>
    /// Reads frames until the provider closes the socket. A clean close is recorded too:
    /// the reconnect that follows it is a gap like any other.
    /// </summary>
    private async Task ReceiveUntilClosedAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        while (socket.State == WebSocketState.Open)
        {
            var (payload, type) = await ReceiveMessageAsync(socket, cancellationToken);
            if (type == WebSocketMessageType.Close)
            {
                Record(FrameEnvelope.ForConnection(gameId, DateTimeOffset.UtcNow, "disconnected",
                    ("detail", $"{socket.CloseStatus} {socket.CloseStatusDescription}".Trim())));
                return;
            }

            var at = DateTimeOffset.UtcNow;
            if (type == WebSocketMessageType.Binary)
            {
                Record(FrameEnvelope.ForBinaryFrame(gameId, at, payload));
            }
            else
            {
                // The websocket layer guarantees a text frame is UTF-8, so decoding and
                // re-encoding it into the envelope keeps every byte the provider sent.
                var text = Encoding.UTF8.GetString(payload);
                Record(FrameEnvelope.ForFrame(gameId, at, text, FrameEnvelope.TypeHint(text)));
            }
            _frames++;
        }
    }

    private static async Task<(byte[] Payload, WebSocketMessageType Type)> ReceiveMessageAsync(
        ClientWebSocket socket, CancellationToken cancellationToken)
    {
        // A boxscore delta ships the whole boxscore — tens of kilobytes, arriving in many
        // parts — so a message is assembled whole and never truncated.
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, cancellationToken);
            message.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        return (message.ToArray(), result.MessageType);
    }

    /// <summary>
    /// Periodic REST boxscore snapshots, in case a delta was missed. A snapshot failure
    /// must never take the socket down with it — the socket is the irreplaceable half.
    /// </summary>
    private async Task SnapshotLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var (status, body) = await feed.GetAsync($"/v1/games/{gameId}/boxscore", cancellationToken);
                if (status == 200)
                {
                    await workingCopy.WriteSnapshotAsync(
                        $"rest/boxscore/{gameId}/{WorkingCopy.Stamp(DateTimeOffset.UtcNow)}.json",
                        body, cancellationToken);
                }
                else
                {
                    logger.LogWarning("[{GameId}] boxscore snapshot HTTP {Status}", gameId, status);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "[{GameId}] boxscore snapshot failed", gameId);
            }

            await Delay(TimeSpan.FromSeconds(options.SnapshotSeconds), cancellationToken);
        }
    }

    private void Record(string line) =>
        workingCopy.AppendFrameLine(gameId, DateTimeOffset.UtcNow, line);

    private static async Task Delay(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Shutting down mid-wait is an ordinary end, not a failure.
        }
    }
}
