using System.Net.WebSockets;

namespace WpblStats.Capture;

/// <summary>
/// The provider, as capture sees it: bytes over HTTP and frames over a websocket. It
/// hands back what arrived — status and body, never a parsed object — because nothing may
/// interpret a response before it is archived.
/// </summary>
public sealed class PrestoFeed(HttpClient http, CaptureOptions options) : IDisposable
{
    /// <summary>Fetches a path, returning the status and the body exactly as received.</summary>
    public async Task<(int Status, byte[] Body)> GetAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, options.BaseUrl + path);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
        return ((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync(cancellationToken));
    }

    /// <summary>The websocket URL for a game's two channels, encoded the way the game
    /// centre encodes them.</summary>
    public Uri WebSocketUri(string gameId) =>
        new($"{options.WebSocketUrl}?channels=game%3A{gameId}%2Cboxscore%3A{gameId}");

    /// <summary>Opens a subscribed socket for a game.</summary>
    public async Task<ClientWebSocket> ConnectAsync(string gameId, CancellationToken cancellationToken)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("User-Agent", options.UserAgent);
        socket.Options.SetRequestHeader("Origin", options.BaseUrl);
        // Match capture.py's ping cadence: a wedged socket that never speaks should fail
        // rather than sit there looking connected.
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        try
        {
            await socket.ConnectAsync(WebSocketUri(gameId), cancellationToken);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public void Dispose() => http.Dispose();
}
