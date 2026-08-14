using System.Text.Json;
using System.Text.Json.Serialization;

namespace WpblStats.Core.Presto;

/// <summary>
/// A parsed page of <c>GET /v1/games/{id}/activity</c> — the complete TrackMan list for a
/// game, of which <c>boxscore.tracking_activity</c> only ever embeds the newest 200
/// (docs/api-recon.md, "TrackMan"; issue #85). The items are the boxscore embed's
/// field-for-field, so they parse to the same <see cref="BoxscoreTrackingActivity"/> and
/// need no mapping of their own; only the envelope differs.
/// </summary>
/// <remarks>
/// Capture pages on <c>offset</c> and archives each page as its own object, so a payload
/// is one page rather than one game's list. Nothing here reassembles them: the rows
/// accumulate on the provider's activity id, so pages land independently and in any order.
/// <para>
/// The envelope's <c>count</c> is deliberately not read. It equalled the page length in
/// every response we have seen, which leaves "items in this page" and "items in the game"
/// indistinguishable — no response has ever exceeded one page — and a parser that guessed
/// wrong would reject good pages. Capture decides paging the same way, on the array's own
/// length.
/// </para>
/// </remarks>
public sealed class TrackingActivityPayload
{
    /// <summary>
    /// The game these activities belong to, taken from the archive key rather than the
    /// body: the path is what files an object under a game, and an empty list has no item
    /// to ask. Every item is checked against it, so a mis-filed object fails loudly
    /// instead of attributing another game's pitches.
    /// </summary>
    public required string GameId { get; init; }

    public required IReadOnlyList<BoxscoreTrackingActivity> Activities { get; init; }

    /// <param name="snapshotKey">
    /// The archive key the body was read from — <c>rest/activity/&lt;game id&gt;/&lt;stamp&gt;-&lt;offset&gt;.json</c>.
    /// </param>
    public static TrackingActivityPayload Parse(string json, string snapshotKey)
    {
        var gameId = GameIdFromKey(snapshotKey);
        var envelope = JsonSerializer.Deserialize<WireEnvelope>(json)
            ?? throw new FormatException("Tracking activity payload deserialized to null.");
        if (envelope.Activity is null)
            throw new FormatException(
                $"Tracking activity payload has no 'activity' list (game_id: '{gameId}').");

        foreach (var wire in envelope.Activity)
        {
            // Cheap, and the only check available: the endpoint is per-game, so an item
            // naming another game means the object was filed under the wrong key and every
            // row it wrote would be attributed to the wrong game.
            if (!string.IsNullOrEmpty(wire.GameId) && wire.GameId != gameId)
                throw new FormatException(
                    $"Tracking activity '{wire.ActivityId}' names game '{wire.GameId}', " +
                    $"but the snapshot is filed under '{gameId}'.");
        }

        return new TrackingActivityPayload
        {
            GameId = gameId,
            Activities = envelope.Activity.Select(a => BoxscorePayload.ToTrackingActivity(a, gameId)).ToList(),
        };
    }

    /// <summary>The archive prefix these pages are captured under.</summary>
    private const string Prefix = "rest/activity/";

    /// <summary>
    /// The game id from <c>rest/activity/&lt;game id&gt;/&lt;file&gt;</c> — the segment
    /// between the prefix and the filename. The prefix is checked rather than assumed:
    /// with only the slashes counted, an object dropped straight under the prefix parses
    /// as a game called "activity", and an empty envelope — the common body here — would
    /// then ledger clean instead of saying anything at all.
    /// </summary>
    private static string GameIdFromKey(string snapshotKey)
    {
        var file = snapshotKey.LastIndexOf('/');
        if (!snapshotKey.StartsWith(Prefix, StringComparison.Ordinal) || file <= Prefix.Length)
            throw new FormatException(
                $"Archive key '{snapshotKey}' does not name a game: expected {Prefix}<game id>/<file>.");

        return snapshotKey[Prefix.Length..file];
    }

    private sealed class WireEnvelope
    {
        [JsonPropertyName("activity")] public List<BoxscorePayload.WireTrackingActivity>? Activity { get; set; }
    }
}
