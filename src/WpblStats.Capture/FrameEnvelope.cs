using System.Buffers;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WpblStats.Capture;

/// <summary>
/// One line of a game's frame log. The envelope wraps what arrived without touching it:
/// <c>raw</c> holds the frame's text exactly as received, and everything else is capture's
/// own note of when and on what it arrived.
/// </summary>
/// <remarks>
/// The field names, their order, and the compact separators match <c>tools/capture.py</c>,
/// so the two recorders' output can be diffed line for line while both run (issue #45).
/// </remarks>
internal static class FrameEnvelope
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        // The Archive holds what the provider said, so a frame's own characters stay as
        // they are rather than being escaped into \uXXXX safety.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>An arriving websocket frame, text or binary.</summary>
    public static string ForFrame(string gameId, DateTimeOffset at, string text, string? typeHint) =>
        Write(gameId, at, "frame", envelope =>
        {
            envelope.WriteString("raw", text);
            if (typeHint is not null)
                envelope.WriteString("type_hint", typeHint);
        });

    /// <summary>
    /// A binary frame. None has ever been observed on this feed, but capture-first means
    /// recording one rather than deciding it cannot happen: the bytes go down as hex,
    /// flagged, so a reader can recover them exactly.
    /// </summary>
    public static string ForBinaryFrame(string gameId, DateTimeOffset at, ReadOnlySpan<byte> payload)
    {
        var hex = Convert.ToHexStringLower(payload);
        return Write(gameId, at, "frame", envelope =>
        {
            envelope.WriteBoolean("binary", true);
            envelope.WriteString("raw", hex);
        });
    }

    /// <summary>
    /// A connection event — the socket opening, dropping, or being let go. These are the
    /// lines that make a gap visible: a reader can tell "capture was not listening here"
    /// apart from "the feed went quiet here".
    /// </summary>
    public static string ForConnection(
        string gameId, DateTimeOffset at, string @event, params (string Name, string Value)[] details) =>
        Write(gameId, at, "connection", envelope =>
        {
            envelope.WriteString("event", @event);
            foreach (var (name, value) in details)
                envelope.WriteString(name, value);
        });

    /// <summary>The frame's <c>type</c>, for tailing convenience only — never load-bearing.</summary>
    public static string? TypeHint(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
                ? type.GetString()
                : null;
        }
        catch (JsonException)
        {
            // An unparseable frame is still archived verbatim; only the hint is lost.
            return null;
        }
    }

    private static string Write(string gameId, DateTimeOffset at, string kind, Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var envelope = new Utf8JsonWriter(buffer, WriterOptions))
        {
            envelope.WriteStartObject();
            envelope.WriteString("received_at",
                at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.ffffff", CultureInfo.InvariantCulture) + "Z");
            envelope.WriteString("game_id", gameId);
            envelope.WriteString("kind", kind);
            body(envelope);
            envelope.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
