using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace WpblStats.Capture;

/// <summary>
/// A socket that stayed open and said nothing for longer than capture is willing to
/// believe. Thrown so the reconnect path handles it exactly as it handles a drop, and so
/// the line it leaves in the Archive says which of the two happened.
/// </summary>
public sealed class SilentSocketException(TimeSpan silence)
    : Exception($"the socket was silent for {silence.TotalSeconds:0.#}s");

/// <summary>
/// One game's capture: a websocket held open until told to stop, reconnecting through
/// whatever drops it, alongside a periodic REST boxscore snapshot as belt and braces and a
/// periodic snapshot of the game's complete tracking list. Every frame is written before
/// anything looks at it.
/// </summary>
/// <remarks>
/// The <paramref name="intent"/> a capture is started with sets its snapshot cadence and
/// never changes: a game that stops being live and starts being watched for
/// reconciliation is stopped and started again by <see cref="ScheduleWatcher"/>, so the
/// change of footing is a boundary in the Archive rather than a variable in here.
/// </remarks>
public sealed class GameCapture(
    string gameId,
    CaptureIntent intent,
    PrestoFeed feed,
    WorkingCopy workingCopy,
    CaptureOptions options,
    ILogger logger)
{
    private int _frames;

    /// <summary>Silence timeouts that have cost a reconnect since the last frame arrived.</summary>
    private int _silentReconnects;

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
            Record(FrameEnvelope.ForClose(gameId, DateTimeOffset.UtcNow, _frames));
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
                if (ex is SilentSocketException)
                    _silentReconnects++;

                // The drop itself goes in the Archive: the gap between this line and the
                // next "open" is exactly what capture did not hear, and nothing
                // downstream may have to infer it. A socket thrown away for silence is
                // recorded the same way, so the Archive says which of the two happened.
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
            // Decided per message rather than per connection, because a frame can buy the
            // bound back mid-connection and the watch has to come back on when it does.
            // Capture connects 45 minutes before first pitch, so a game's *normal* opening
            // is a long silence: a bound spent there and never re-armed would leave the
            // rest of the game — the part that matters — unwatched.
            //
            // Cancelling a receive aborts the socket, so "spent" cannot mean "keep waiting
            // on this one with the timeout off": it has to mean not arming the timeout at
            // all until a frame arrives.
            var silence = _silentReconnects < options.MaxSilentReconnects && options.SilenceSeconds > 0
                ? TimeSpan.FromSeconds(options.SilenceSeconds)
                : Timeout.InfiniteTimeSpan;

            var (payload, type) = await ReceiveMessageAsync(socket, silence, cancellationToken);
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
            // A frame is the evidence that this socket is alive, so it buys the whole
            // bound back: a wedge after a quiet stretch is caught like any other.
            _silentReconnects = 0;
        }
    }

    private static async Task<(byte[] Payload, WebSocketMessageType Type)> ReceiveMessageAsync(
        ClientWebSocket socket, TimeSpan silence, CancellationToken cancellationToken)
    {
        // The silence timeout is per message, not per connection: a socket that delivered
        // something an hour ago and nothing since is as wedged as one that never spoke.
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        quiet.CancelAfter(silence);

        // A boxscore delta ships the whole boxscore — tens of kilobytes, arriving in many
        // parts — so a message is assembled whole and never truncated.
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            try
            {
                result = await socket.ReceiveAsync(buffer, quiet.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new SilentSocketException(silence);
            }
            message.Write(buffer, 0, result.Count);
            // The deadline is between arrivals, not around a whole message: an 83 KB
            // boxscore delta arrives in dozens of parts, and a socket delivering them is
            // the opposite of silent.
            quiet.CancelAfter(silence);
        }
        while (!result.EndOfMessage);

        return (message.ToArray(), result.MessageType);
    }

    /// <summary>
    /// Periodic REST snapshots: the boxscore, in case a delta was missed, and the game's
    /// tracking list. A snapshot failure must never take the socket down with it — the
    /// socket is the irreplaceable half — and the two are contained separately, so a
    /// provider having a bad minute with one still files the other.
    /// <para>
    /// A game being watched for reconciliation is polled far more slowly: nothing else
    /// about it will change again, and the tracking burst it is being watched for arrives
    /// once (<see cref="CaptureOptions.ReconciliationSnapshotSeconds"/>).
    /// </para>
    /// </summary>
    private async Task SnapshotLoopAsync(CancellationToken cancellationToken)
    {
        var cadence = TimeSpan.FromSeconds(intent == CaptureIntent.Reconciliation
            ? options.ReconciliationSnapshotSeconds
            : options.SnapshotSeconds);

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

            try
            {
                await SnapshotTrackingAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "[{GameId}] tracking snapshot failed", gameId);
            }

            await Delay(cadence, cancellationToken);
        }
    }

    /// <summary>How many activities to ask for at once. The endpoint accepts it and the
    /// largest game seen so far is 384, so one request is the normal case.</summary>
    private const int TrackingPageSize = 1000;

    /// <summary>
    /// A bound on paging, so a provider that ignored <c>offset</c> and served page one
    /// forever would cost a cycle rather than the container. Twenty pages is fifty times
    /// the largest game observed.
    /// </summary>
    private const int MaxTrackingPages = 20;

    /// <summary>
    /// Snapshots the game's complete tracking list from
    /// <c>/v1/games/{id}/activity</c> — the endpoint the game centre never calls, and the
    /// only place the full list is served. <c>boxscore.tracking_activity</c> is capped at
    /// the newest 200, so the boxscore snapshot above is not a substitute for this
    /// (api-recon, "TrackMan"; issue #85).
    /// </summary>
    /// <remarks>
    /// An empty list is archived like any other body. It is not nothing: a game the
    /// provider has no tracking for yet is exactly what a reader needs in order to date the
    /// arrival of the burst, and deciding not to file a response on the strength of what is
    /// in it would be capture reading the feed.
    /// </remarks>
    private async Task SnapshotTrackingAsync(CancellationToken cancellationToken)
    {
        // One stamp for every page of one pass, so the pages of a list file together and a
        // reader can tell them from the next pass's.
        var stamp = WorkingCopy.Stamp(DateTimeOffset.UtcNow);

        for (var page = 0; page < MaxTrackingPages; page++)
        {
            var offset = page * TrackingPageSize;
            var (status, body) = await feed.GetAsync(
                $"/v1/games/{gameId}/activity?limit={TrackingPageSize}&offset={offset}", cancellationToken);
            if (status != 200)
            {
                // Not archived: an error body under this prefix is not a tracking list, and
                // ingest would fail on it every cycle from now on.
                logger.LogWarning("[{GameId}] tracking snapshot HTTP {Status}", gameId, status);
                return;
            }

            await workingCopy.WriteSnapshotAsync(
                $"rest/activity/{gameId}/{stamp}-{offset:D6}.json", body, cancellationToken);

            // Archived first, then read — the snapshot is the artifact, and this parse only
            // decides whether to ask for another page.
            if (TrackingActivityCount(body) < TrackingPageSize)
                return;
        }

        logger.LogWarning("[{GameId}] tracking list still full after {Pages} pages; stopping",
            gameId, MaxTrackingPages);
    }

    /// <summary>
    /// The number of activities in an archived page. A body that will not parse counts as a
    /// short page: it is already in the Archive, and guessing that more pages follow it
    /// would ask the provider the same question twenty times over.
    /// </summary>
    private static int TrackingActivityCount(ReadOnlySpan<byte> body)
    {
        try
        {
            using var document = JsonDocument.Parse(body.ToArray());
            return document.RootElement.TryGetProperty("activity", out var activity)
                   && activity.ValueKind == JsonValueKind.Array
                ? activity.GetArrayLength()
                : 0;
        }
        catch (JsonException)
        {
            return 0;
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
