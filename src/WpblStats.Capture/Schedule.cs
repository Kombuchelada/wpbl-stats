using System.Globalization;
using System.Text.Json;
using WpblStats.Core.Curation;

namespace WpblStats.Capture;

/// <summary>
/// What the schedule says about one game — the few fields capture needs to decide whether
/// to hold a socket open, and nothing else.
/// </summary>
/// <param name="ScheduledStart">When the game starts: the corrected value rather than the
/// served one (api-recon caveat 22), which is what the windows are measured from.</param>
/// <param name="ServedStart">The start exactly as the feed sent it. Kept beside the
/// corrected one because a correction can only ever be as right as its assumption about
/// where the game is played, and capture will not bet a first pitch on that assumption:
/// it connects ahead of whichever start comes first.</param>
public sealed record ScheduledGame(
    string GameId, string SeasonId, string Status, DateTimeOffset? ScheduledStart,
    DateTimeOffset? ServedStart, DateTimeOffset? CompletedAt);

/// <summary>Why capture is listening to a game, which is also how often it polls it.</summary>
public enum CaptureIntent
{
    /// <summary>Not listening.</summary>
    None,

    /// <summary>A game about to be played, being played, or only just finished: the frames
    /// are arriving now and cannot be had later.</summary>
    Live,

    /// <summary>A game long final, held open for the reconciliation burst that arrives
    /// days afterwards (#68). Silence is the expected state here, not a symptom.</summary>
    Reconciliation,
}

/// <summary>
/// Reading the schedule, capture's way: enough of it to choose what to listen to, and no
/// more. The archived snapshot is the artifact — this parse only steers the sockets, so
/// it tolerates anything rather than rejecting a payload the Archive already holds.
/// </summary>
public static class Schedule
{
    /// <summary>Connect this long before first pitch: a spurious early connection is far
    /// cheaper than a missed frame.</summary>
    private static readonly TimeSpan PreGameLead = TimeSpan.FromMinutes(45);

    /// <summary>Keep listening this long past a completed game — status transitions lag,
    /// and late corrections are real.</summary>
    private static readonly TimeSpan PostGameGrace = TimeSpan.FromMinutes(30);

    /// <summary>Stop capturing a schedule entry that never transitions (the ghost entries
    /// in docs/api-recon.md) as though it were live. It is still watched for
    /// reconciliation after this, on the slow cadence, until the window closes.</summary>
    private static readonly TimeSpan StaleGameCutoff = TimeSpan.FromHours(8);

    public static IReadOnlyList<ScheduledGame> Parse(ReadOnlySpan<byte> body)
    {
        using var document = JsonDocument.Parse(body.ToArray());
        if (!document.RootElement.TryGetProperty("games", out var games) || games.ValueKind != JsonValueKind.Array)
            return [];

        var scheduled = new List<ScheduledGame>();
        foreach (var game in games.EnumerateArray())
        {
            if (Text(game, "game_id") is not { Length: > 0 } gameId)
                continue;
            var served = Instant(game, "scheduled_start");
            scheduled.Add(new ScheduledGame(
                gameId, Text(game, "season_id") ?? "", Text(game, "status") ?? "",
                Corrected(served, game), served, Instant(game, "completed_at")));
        }
        return scheduled;
    }

    /// <summary>
    /// How many entries a page of the schedule served, whether or not <see cref="Parse"/>
    /// could read them. It is the provider's answer to "is there more?", so it is counted
    /// off the raw array: an entry with no game id is one this parse drops and one that
    /// still filled a place in the page, and confusing the two would end the walk a page
    /// early. <c>count</c> beside the array is the page's length too (api-recon caveat 48),
    /// which is the same number and one the provider could change the meaning of.
    /// </summary>
    /// <remarks>
    /// A body that will not parse counts as a short page, exactly as a tracking page does:
    /// it is already in the Archive, and guessing that more pages follow it would ask the
    /// provider the same question twenty times over.
    /// </remarks>
    public static int EntryCount(ReadOnlySpan<byte> body)
    {
        try
        {
            using var document = JsonDocument.Parse(body.ToArray());
            return document.RootElement.TryGetProperty("games", out var games)
                   && games.ValueKind == JsonValueKind.Array
                ? games.GetArrayLength()
                : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    /// <summary>
    /// The seasons the schedule mentions, in first-listed order. This is where capture
    /// learns which standings tables exist: the season id is a field of the schedule it
    /// already fetches, so nothing has to be configured and a second season starts being
    /// captured the day the feed lists a game in it.
    /// </summary>
    public static IReadOnlyList<string> SeasonIds(IEnumerable<ScheduledGame> games) =>
        games.Select(game => game.SeasonId)
            .Where(seasonId => seasonId.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Why — if at all — capture should be holding a socket open for this game at
    /// <paramref name="now"/>. <paramref name="reconciliationWindow"/> is how long past
    /// finality a game is still watched for its TrackMan burst; zero turns that off.
    /// </summary>
    public static CaptureIntent IntentFor(
        ScheduledGame game, DateTimeOffset now, TimeSpan reconciliationWindow)
    {
        var status = game.Status.ToLowerInvariant();

        // Finality is checked first, unlike in capture.py: a game that ended in a rain
        // delay reads "Final - Weather Delay", which its delay-means-live rule matches
        // forever, so it holds a socket on a finished game for as long as it runs.
        if (status.Contains("final") || status.Contains("complete"))
        {
            if ((game.CompletedAt ?? game.ScheduledStart) is not { } ended)
                return CaptureIntent.None;

            // Final is where *live* capture ends, not where listening does: TrackMan
            // reconciles days later (docs/api-recon.md § TrackMan). The watch is also what
            // takes the game's complete tracking list, hourly, for as long as it runs — so
            // the window is now the bound on backfilling a burst as well as on hearing it.
            // Bounded either way, so the Archive is never accumulating sockets on games
            // nothing will ever be said about again.
            var since = now - ended;
            if (since < PostGameGrace)
                return CaptureIntent.Live;

            return since < reconciliationWindow ? CaptureIntent.Reconciliation : CaptureIntent.None;
        }

        if (status.Contains("in progress") || status.Contains("delay"))
            return CaptureIntent.Live;

        if (game.ScheduledStart is not { } start)
            return CaptureIntent.None;

        // The lead runs from whichever of the two starts comes first, which today means
        // the served one on the 29 entries the correction moves. The correction is a
        // curated fact about a season played in one Central stadium (api-recon caveat 22),
        // not a rule, and the day it is wrong about an entry it is wrong by an hour in the
        // one direction capture cannot afford: connecting after first pitch loses frames
        // that do not come again. Waiting on the earlier start keeps the old margin, and a
        // spurious early connection is the trade PreGameLead already names.
        var connectFrom = game.ServedStart is { } served && served < start ? served : start;

        if (now < connectFrom - PreGameLead)
            return CaptureIntent.None;

        if (now <= start + StaleGameCutoff)
            return CaptureIntent.Live;

        // Past the stale cutoff with a status that never reached "final" — either a game
        // the provider forgot to close out, or one of the ghost entries that never starts
        // at all (docs/api-recon.md). Nothing in the payload tells the two apart, so both
        // get the watch: a ghost costs a quiet socket for a few days, and the game that
        // was really played would otherwise reconcile its tracking into an empty room.
        // The window runs from the scheduled start here, there being no completion to
        // measure from.
        return now - start < reconciliationWindow ? CaptureIntent.Reconciliation : CaptureIntent.None;
    }

    /// <summary>
    /// When the game really starts. The feed serves a start rendered through the zone its
    /// entry happens to carry, and that is the provider's Eastern default on all but four
    /// entries of the season while every game is played in Central (api-recon caveat 22),
    /// so the same correction ingest applies is applied here — otherwise the 45-minute
    /// pre-game lead is really 105, and the two windows measured from a start when there
    /// is no <c>completed_at</c> close an hour early.
    /// </summary>
    /// <remarks>
    /// Wrapped, unlike ingest's call, because this is capture: the parse exists to steer
    /// sockets and must tolerate anything rather than reject a payload the Archive already
    /// holds (ADR-0003). The correction is deliberately strict about one thing — it throws
    /// if the venue's own zone won't resolve, so that ingest can never quietly store every
    /// start an hour early — and that is exactly the failure capture must not inherit: a
    /// host with a thin tz database would stop capture reading the schedule at all, which
    /// costs frames that cannot be had again. An hour of wrong window costs nothing like
    /// that, so anything the correction can't answer leaves the served instant standing.
    /// </remarks>
    private static DateTimeOffset? Corrected(DateTimeOffset? served, JsonElement game)
    {
        try
        {
            return ScheduledStartCorrection.Instant(served, ProviderTimeZone(game));
        }
        catch
        {
            return served;
        }
    }

    /// <summary>The zone the feed rendered the start through, or an empty string when the
    /// payload doesn't say — which the correction reads as "nothing to go on".</summary>
    private static string ProviderTimeZone(JsonElement game) =>
        game.TryGetProperty("presto_data", out var presto) && presto.ValueKind == JsonValueKind.Object
            ? Text(presto, "timeZone") ?? ""
            : "";

    private static string? Text(JsonElement game, string name) =>
        game.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static DateTimeOffset? Instant(JsonElement game, string name) =>
        DateTimeOffset.TryParse(Text(game, name), CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
}
