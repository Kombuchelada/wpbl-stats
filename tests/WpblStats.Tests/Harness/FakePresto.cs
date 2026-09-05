using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WpblStats.Capture;

namespace WpblStats.Tests.Harness;

/// <summary>One frame as the provider would put it on the wire.</summary>
public sealed record PrestoFrame(byte[] Payload, bool Binary = false);

/// <summary>
/// What one websocket connection gets: some frames, and then either a socket left open or
/// one dropped without ceremony. Sessions are handed out in connection order — the second
/// session is what a reconnecting capture sees — and the last one repeats.
/// </summary>
/// <param name="Drop">End the connection by abort rather than a close handshake.</param>
/// <param name="DropWhen">
/// Awaited before the abort, so a test can drop the socket at a moment it has already
/// observed rather than at one it hopes for. Without it the abort races the client's
/// receive loop: sending a frame only puts it on the wire, and an abort discards whatever
/// the client has not read yet — so on a machine with a spare core the frames arrive, and
/// on a single-core one they are lost. Leave null when the frames before the drop are not
/// what the test is about.
/// </param>
public sealed record PrestoSession(
    IReadOnlyList<PrestoFrame> Frames, bool Drop = false, Task? DropWhen = null);

/// <summary>
/// A local stand-in for the Presto feed: it serves bytes drawn from the real Archive over
/// REST and replays recorded frames over a websocket, so capture can be tested on what it
/// archives rather than on how it is wired (ADR-0003). It also stands in for the
/// dead-man's-switch endpoint, since that ping is part of a sync cycle's behaviour.
/// </summary>
public sealed class FakePresto : IAsyncDisposable
{
    private readonly WebApplication _app;
    private int _connections;

    private FakePresto(WebApplication app) => _app = app;

    /// <summary>The pages served for <c>/v1/games</c>, verbatim, in offset order. One page
    /// holding nothing until a test says otherwise.</summary>
    private readonly List<byte[]> _schedulePages = ["""{"count":0,"games":[]}"""u8.ToArray()];

    /// <summary>Guards <see cref="_schedulePages"/>: tests move the schedule on while
    /// capture is polling it.</summary>
    private readonly Lock _scheduleGate = new();

    /// <summary>The body served for <c>/v1/games</c>, verbatim — the schedule as one page,
    /// which is what a test that is not about paging means by it.</summary>
    public byte[] Schedule
    {
        get
        {
            lock (_scheduleGate)
                return _schedulePages[0];
        }
        set
        {
            lock (_scheduleGate)
            {
                _schedulePages.Clear();
                _schedulePages.Add(value);
            }
        }
    }

    /// <summary>
    /// Serves the schedule a page at a time, in offset order. A page answers the request
    /// whose <c>offset</c> is where that page starts — counted off the pages' own
    /// <c>games</c> arrays — and every other offset is answered with the empty envelope the
    /// provider serves past the end of a collection.
    /// </summary>
    /// <remarks>
    /// <c>limit</c> is recorded and decides nothing, which is the point: the observed feed
    /// honours it, but a page is the provider's to choose — it served 50 entries to a
    /// request that asked for no limit at all, and that truncated the season for a fortnight
    /// (api-recon caveat 48). A capture that only works when it is given the page size it
    /// asked for is the bug itself, so nothing here hands it that.
    /// </remarks>
    public void ServeSchedulePages(params byte[][] pages)
    {
        lock (_scheduleGate)
        {
            _schedulePages.Clear();
            _schedulePages.AddRange(pages);
        }
    }

    /// <summary>The page whose entries start at <paramref name="offset"/>, or the empty
    /// envelope when no page does.</summary>
    private byte[] SchedulePageAt(int offset)
    {
        lock (_scheduleGate)
        {
            var start = 0;
            foreach (var page in _schedulePages)
            {
                if (start == offset)
                    return page;
                start += ScheduleEntryCount(page);
            }

            return """{"count":0,"games":[]}"""u8.ToArray();
        }
    }

    private static int ScheduleEntryCount(byte[] page)
    {
        using var document = JsonDocument.Parse(page);
        return document.RootElement.TryGetProperty("games", out var games)
               && games.ValueKind == JsonValueKind.Array
            ? games.GetArrayLength()
            : 0;
    }

    /// <summary>Each schedule request's limit and offset, in order. What a poll costs the
    /// provider is no longer what it costs the Archive — a repeat is not filed (#57) — so a
    /// test about cadence has to count requests rather than objects.</summary>
    public ConcurrentQueue<(string Limit, string Offset)> ScheduleRequests { get; } = new();

    /// <summary>Each boxscore request's game id, in order.</summary>
    public ConcurrentQueue<string> BoxscoreRequests { get; } = new();

    /// <summary>Bodies served for <c>/v1/games/{id}/boxscore</c>, verbatim, by game id.</summary>
    public ConcurrentDictionary<string, byte[]> Boxscores { get; } = new();

    /// <summary>
    /// Bodies served for <c>/v1/seasons/{id}/standings</c>, verbatim, by season id. Empty
    /// by default, so a capture test that is not about standings serves a 404 for them
    /// and archives nothing — the same as a season the provider has no table for.
    /// </summary>
    public ConcurrentDictionary<string, byte[]> Standings { get; } = new();

    /// <summary>
    /// Bodies served for <c>/v1/games/{id}/activity</c>, verbatim, one per page in offset
    /// order. Empty by default, so a capture test that is not about tracking is served the
    /// empty envelope a game with no tracking gets.
    /// </summary>
    public IDictionary<string, IList<byte[]>> Activities { get; } =
        new ConcurrentDictionary<string, IList<byte[]>>();

    /// <summary>Each tracking request's game id, limit and offset, in order.</summary>
    public ConcurrentQueue<(string GameId, string Limit, string Offset)> ActivityRequests { get; } = new();

    /// <summary>The status served for <c>/v1/games/{id}/activity</c>. 200 unless a test is
    /// about the provider having a bad minute with it.</summary>
    public int ActivityStatus { get; set; } = 200;

    /// <summary>The pages configured for a game's tracking list, created empty on first mention.</summary>
    public IList<byte[]> ActivityPagesFor(string gameId)
    {
        if (!Activities.TryGetValue(gameId, out var pages))
            Activities[gameId] = pages = [];
        return pages;
    }

    /// <summary>What each successive websocket connection is served.</summary>
    public IList<PrestoSession> Sessions { get; } = [];

    /// <summary>The <c>channels</c> query of every connection, in order.</summary>
    public ConcurrentQueue<string> Subscriptions { get; } = new();

    /// <summary>Dead-man's-switch pings received.</summary>
    public ConcurrentQueue<DateTimeOffset> Pings { get; } = new();

    /// <summary>
    /// Bodies served for the league's WordPress collections, keyed by their <c>wp/v2</c>
    /// rest base — four post types and one taxonomy — one body per page in page order. That is a second provider on a second host in production; it is
    /// served here so no test reaches the real marketing site, and left empty by default
    /// so a capture test that is not about it captures nothing from it.
    /// </summary>
    public IDictionary<string, IList<byte[]>> LeaguePages { get; } =
        new ConcurrentDictionary<string, IList<byte[]>>();

    /// <summary>The player directory's pages — the collection most tests mean.</summary>
    public IList<byte[]> PlayerDirectoryPages => PagesFor("wpbl_player");

    /// <summary>Each league-site request's rest base, page number and user-agent, in order.</summary>
    public ConcurrentQueue<(string RestBase, int Page, string UserAgent)> LeagueRequests { get; } = new();

    /// <summary>The pages configured for a rest base, created empty on first mention.</summary>
    public IList<byte[]> PagesFor(string restBase)
    {
        if (!LeaguePages.TryGetValue(restBase, out var pages))
            LeaguePages[restBase] = pages = [];
        return pages;
    }

    public int Connections => Volatile.Read(ref _connections);

    /// <summary>Known only once the server has bound its port.</summary>
    public string BaseUrl { get; private set; } = "";

    public string WebSocketUrl => BaseUrl.Replace("http://", "ws://") + "/v1/ws";

    public string HeartbeatUrl => BaseUrl + "/ping";

    public static async Task<FakePresto> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var app = builder.Build();

        var presto = new FakePresto(app);
        app.UseWebSockets();
        // Results.Bytes, not Results.Json: the point of this server is that what capture
        // archives is what was served, down to the byte.
        app.MapGet("/v1/games", (HttpContext http) =>
        {
            presto.ScheduleRequests.Enqueue(
                (http.Request.Query["limit"].ToString(), http.Request.Query["offset"].ToString()));
            var offset = int.TryParse(http.Request.Query["offset"], out var requested) ? requested : 0;
            return Results.Bytes(presto.SchedulePageAt(offset), "application/json");
        });
        app.MapGet("/v1/games/{gameId}/boxscore", (string gameId) =>
        {
            presto.BoxscoreRequests.Enqueue(gameId);
            return presto.Boxscores.TryGetValue(gameId, out var body)
                ? Results.Bytes(body, "application/json")
                : Results.NotFound();
        });
        app.MapGet("/v1/games/{gameId}/activity", (HttpContext http, string gameId) =>
        {
            presto.ActivityRequests.Enqueue(
                (gameId, http.Request.Query["limit"].ToString(), http.Request.Query["offset"].ToString()));
            if (presto.ActivityStatus != 200)
                return Results.StatusCode(presto.ActivityStatus);

            var pages = presto.Activities.TryGetValue(gameId, out var configured) ? configured : [];
            var offset = int.TryParse(http.Request.Query["offset"], out var requested) ? requested : 0;
            var limit = int.TryParse(http.Request.Query["limit"], out var asked) ? asked : 1000;
            // Pages are served by ordinal, so a fixture's second page answers the second
            // request whatever the page size the client happens to be asking for.
            var page = limit > 0 ? offset / limit : 0;
            return page >= 0 && page < pages.Count
                ? Results.Bytes(pages[page], "application/json")
                : Results.Bytes("""{"activity":[],"count":0}"""u8.ToArray(), "application/json");
        });
        app.MapGet("/v1/seasons/{seasonId}/standings", (string seasonId) =>
            presto.Standings.TryGetValue(seasonId, out var body)
                ? Results.Bytes(body, "application/json")
                : Results.NotFound());
        // One route for post types and taxonomies alike, because that is how WordPress
        // serves them: `wp/v2/wpbl_game` and `wp/v2/game_type` differ only in the segment
        // (issue #208).
        app.MapGet("/wp-json/wp/v2/{restBase}", (HttpContext http, string restBase) =>
        {
            var page = int.TryParse(http.Request.Query["page"], out var requested) ? requested : 1;
            presto.LeagueRequests.Enqueue((restBase, page, http.Request.Headers.UserAgent.ToString()));

            var pages = presto.LeaguePages.TryGetValue(restBase, out var configured) ? configured : [];
            if (page < 1 || page > pages.Count)
                return Results.NotFound();

            // WordPress's own pagination header, which is how capture learns there is a
            // second page without guessing.
            http.Response.Headers[LeagueSite.TotalPagesHeader] = pages.Count.ToString();
            return Results.Bytes(pages[page - 1], "application/json");
        });
        app.MapGet("/ping", () =>
        {
            presto.Pings.Enqueue(DateTimeOffset.UtcNow);
            return Results.Ok();
        });
        app.Map("/v1/ws", presto.ServeWebSocketAsync);

        await app.StartAsync();
        presto.BaseUrl = app.Urls.First();
        return presto;
    }

    /// <summary>Frames read from a slice of the real Archive: the envelopes' <c>raw</c>
    /// text, put back on the wire exactly as it arrived the first time.</summary>
    public static async Task<IReadOnlyList<PrestoFrame>> RecordedFramesAsync(string fixtureFileName)
    {
        var lines = await File.ReadAllLinesAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureFileName));
        return [.. lines
            .Where(line => line.Length > 0)
            .Select(line => JsonDocument.Parse(line).RootElement)
            .Where(envelope => envelope.GetProperty("kind").GetString() == "frame")
            .Select(envelope => new PrestoFrame(
                Encoding.UTF8.GetBytes(envelope.GetProperty("raw").GetString()!)))];
    }

    private async Task ServeWebSocketAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        Subscriptions.Enqueue(context.Request.Query["channels"].ToString());
        var index = Interlocked.Increment(ref _connections) - 1;
        var session = Sessions.Count == 0
            ? new PrestoSession([])
            : Sessions[Math.Min(index, Sessions.Count - 1)];

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        foreach (var frame in session.Frames)
        {
            await socket.SendAsync(
                frame.Payload,
                frame.Binary ? WebSocketMessageType.Binary : WebSocketMessageType.Text,
                endOfMessage: true,
                context.RequestAborted);
        }

        if (session.Drop)
        {
            if (session.DropWhen is not null)
                await session.DropWhen;

            // No close handshake: the socket simply goes away, which is what a real drop
            // mid-game looks like.
            context.Abort();
            return;
        }

        await HoldOpenAsync(socket, context.RequestAborted);
    }

    private static async Task HoldOpenAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[1024];
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var received = await socket.ReceiveAsync(buffer, cancellationToken);
                if (received.MessageType == WebSocketMessageType.Close)
                    return;
            }
        }
        catch (OperationCanceledException)
        {
            // The test is finishing.
        }
        catch (WebSocketException)
        {
            // The client went away without a handshake — its business, not ours.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
