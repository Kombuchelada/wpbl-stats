using Microsoft.Extensions.Configuration;

namespace WpblStats.Capture;

/// <summary>
/// Everything capture reads from configuration, under <c>Capture:</c>. The provider's
/// base URLs are settings rather than constants so the service can be pointed at a fake
/// Presto in tests; the defaults are the real feed, so a deployment configures only what
/// it moves.
/// </summary>
/// <remarks>
/// Where the sync writes to is <em>not</em> here: that is the archive store's own
/// <c>Archive:</c> configuration, shared with ingest (<c>ArchiveStoreFactory</c>).
/// </remarks>
public sealed class CaptureOptions
{
    public string BaseUrl { get; init; } = "https://stats.womensprobaseballleague.com";

    public string WebSocketUrl { get; init; } = "wss://stats.womensprobaseballleague.com/v1/ws";

    /// <summary>
    /// The league's own marketing site, which is where every biographical field lives —
    /// a second provider on a second host (issue #33).
    /// </summary>
    public string LeagueSiteUrl { get; init; } = "https://www.womensprobaseballleague.com";

    /// <summary>Where captured bytes land first. The bucket is canonical; this is the
    /// working copy the sync pushes from (ADR-0003).</summary>
    public string WorkingCopy { get; init; } = "archive";

    /// <summary>Seconds between schedule polls.</summary>
    public double PollSeconds { get; init; } = 60;

    /// <summary>Seconds between REST boxscore snapshots per captured game.</summary>
    public double SnapshotSeconds { get; init; } = 120;

    /// <summary>
    /// How long past finality a game is still listened to, for the TrackMan
    /// reconciliation burst that arrives days after it ended (#68). Zero or less turns the
    /// watch off, leaving capture stopping at finality as it did before.
    /// <para>
    /// Twelve days, raised from five on 2026-08-08. Five was set against the arrivals
    /// known then — 8als reconciled 1.7 days after its final, qk2 within 4 — and 8als
    /// went on to be revised at <em>+5.40 days</em>, past a window that would have closed
    /// at five. That revision was cosmetic (a diacritic repair, caveat 7) and every
    /// substantive change to it landed by +3.37 days, so this is not evidence that
    /// corrections routinely run long; it is evidence that the observed range is wider
    /// than the bound drawn around it, and the bound was drawn from two games. Note the
    /// only reason that arrival was seen at all is capture.py holding a live socket on a
    /// "Final - Weather Delay" game forever — the bug <see cref="Schedule.IntentFor"/>
    /// fixes — so five days was never tested by anything that would have caught it.
    /// </para>
    /// <para>
    /// The bound is still the point: a watch is a socket that will be silent for days,
    /// which is the dead-socket shape <see cref="CaptureAll"/> is kept out of production
    /// for, and only a window that closes keeps it from accumulating one per game played,
    /// forever. Twelve days of hourly REST snapshots is ~288 objects per game — the price
    /// of a wider net on the one thing that cannot be re-captured.
    /// </para>
    /// </summary>
    public double ReconciliationDays { get; init; } = 12;

    /// <summary>
    /// Seconds between REST boxscore snapshots of a game being watched for reconciliation.
    /// Hourly rather than <see cref="SnapshotSeconds"/>, because nothing else about a
    /// finished game changes and the same bytes archived 720 times a day are the same
    /// bytes. It is partial cover rather than a second copy: the REST list is capped at
    /// the newest 200 activities, so a burst that fired while the socket happened to be
    /// reconnecting is recovered from its tail only, and nothing earlier is anywhere.
    /// </summary>
    public double ReconciliationSnapshotSeconds { get; init; } = 3600;

    /// <summary>
    /// Hours between captures of the league's WordPress records — players, venues, teams
    /// and games. Daily: this is roster and schedule metadata, it changes on the scale of
    /// signings, and their robots position asks for a reference-use cadence, not a poll.
    /// Zero or less turns the capture off.
    /// </summary>
    public double LeagueRecordHours { get; init; } = 24;

    /// <summary>
    /// Seconds between captures of each season's published standings — the table the site
    /// shows, taken from the league rather than computed here (docs/api-recon.md caveat 4).
    /// Five minutes: it only moves when a game goes final, and it is 2 KB that would
    /// otherwise be filed identically once a minute forever. Zero or less turns it off.
    /// </summary>
    public double StandingsSeconds { get; init; } = 300;

    /// <summary>Seconds between disk-to-bucket sync cycles.</summary>
    public double SyncSeconds { get; init; } = 60;

    /// <summary>
    /// How often a file that is still being appended to gets re-synced. A game's frame
    /// log grows for hours and every sync re-uploads the whole object, so this trades
    /// bucket writes (and versions) against how much of a live game a lost droplet would
    /// cost. A file that has stopped growing syncs on the next cycle regardless.
    /// </summary>
    public double LiveSyncSeconds { get; init; } = 600;

    /// <summary>First websocket reconnect delay; it doubles up to <see cref="MaxReconnectSeconds"/>.</summary>
    public double ReconnectSeconds { get; init; } = 1;

    public double MaxReconnectSeconds { get; init; } = 30;

    /// <summary>
    /// How long a socket may go without a frame before capture treats it as dead and
    /// reconnects. The gap the dead-man's switch cannot see is a socket that is open but
    /// silent: cycles complete, syncs succeed, the switch pings, and nothing is being
    /// recorded (#44).
    /// <para>
    /// Generous on purpose, and configurable because this feed's normal quiet stretches —
    /// between innings, pitching changes, a delay — are not yet measured. A needless
    /// reconnect costs an <c>error</c> line and a resubscribe; a missed wedge costs a
    /// game that cannot be recaptured, so tune it downwards only against evidence. Zero
    /// or less turns the timeout off.
    /// </para>
    /// </summary>
    public double SilenceSeconds { get; init; } = 600;

    /// <summary>
    /// How many times in a row silence may trigger a reconnect before capture accepts
    /// that the game is quiet rather than wedged, and simply holds the socket open.
    /// <para>
    /// The bound exists because silence is only meaningful against a belief that frames
    /// should be arriving, and that belief — <see cref="Schedule.IntentFor"/> — can be
    /// wrong: a game that is actually over but reads as live would otherwise reconnect
    /// every <see cref="SilenceSeconds"/> for as long as capture runs. A single frame
    /// resets the count, so a genuine wedge after a quiet stretch is still caught.
    /// </para>
    /// <para>
    /// It bounds a reconciliation watch the same way, where silence is not a wrong belief
    /// but the expected state for days: a few reconnects prove the socket is real, and
    /// then capture settles in to wait.
    /// </para>
    /// </summary>
    public int MaxSilentReconnects { get; init; } = 3;

    /// <summary>
    /// The dead-man's switch: pinged after every sync cycle that completed without a
    /// failure. Unset (the default) means no ping — a local run has nobody watching it.
    /// </summary>
    public string? HeartbeatUrl { get; init; }

    /// <summary>
    /// Game ids to capture regardless of what the schedule says, comma-separated —
    /// <c>capture.py --game</c>'s override, for a game the schedule describes wrongly.
    /// </summary>
    public IReadOnlyList<string> Games { get; init; } = [];

    /// <summary>
    /// Capture every game the schedule lists, whatever their status —
    /// <c>capture.py --all</c>. Exists for the side-by-side against capture.py (#45):
    /// the two disagree about *which* games to capture (api-recon quirk 16), so
    /// comparing what they record means taking selection out of the comparison first.
    /// Ignored when <see cref="Games"/> is set, which is the narrower override.
    /// <para>
    /// Not for production. It opens a socket per listed game, including ones that
    /// finished days ago and will never send a frame, and those sockets look exactly
    /// like healthy quiet ones to the dead-man's switch.
    /// </para>
    /// </summary>
    public bool CaptureAll { get; init; }

    public string UserAgent { get; init; } =
        "wpbl-stats-capture/1.0 (archival; contact via github.com/Kombuchelada/wpbl-stats)";

    public static CaptureOptions From(IConfiguration configuration)
    {
        var capture = configuration.GetSection("Capture");
        var defaults = new CaptureOptions();
        return new CaptureOptions
        {
            BaseUrl = (capture["BaseUrl"] ?? defaults.BaseUrl).TrimEnd('/'),
            WebSocketUrl = (capture["WebSocketUrl"] ?? defaults.WebSocketUrl).TrimEnd('/'),
            LeagueSiteUrl = (capture["LeagueSiteUrl"] ?? defaults.LeagueSiteUrl).TrimEnd('/'),
            WorkingCopy = capture["WorkingCopy"] ?? defaults.WorkingCopy,
            PollSeconds = capture.GetValue("PollSeconds", defaults.PollSeconds),
            SnapshotSeconds = capture.GetValue("SnapshotSeconds", defaults.SnapshotSeconds),
            ReconciliationDays = capture.GetValue("ReconciliationDays", defaults.ReconciliationDays),
            ReconciliationSnapshotSeconds = capture.GetValue(
                "ReconciliationSnapshotSeconds", defaults.ReconciliationSnapshotSeconds),
            LeagueRecordHours = capture.GetValue("LeagueRecordHours", defaults.LeagueRecordHours),
            StandingsSeconds = capture.GetValue("StandingsSeconds", defaults.StandingsSeconds),
            SyncSeconds = capture.GetValue("SyncSeconds", defaults.SyncSeconds),
            LiveSyncSeconds = capture.GetValue("LiveSyncSeconds", defaults.LiveSyncSeconds),
            ReconnectSeconds = capture.GetValue("ReconnectSeconds", defaults.ReconnectSeconds),
            MaxReconnectSeconds = capture.GetValue("MaxReconnectSeconds", defaults.MaxReconnectSeconds),
            SilenceSeconds = capture.GetValue("SilenceSeconds", defaults.SilenceSeconds),
            MaxSilentReconnects = capture.GetValue("MaxSilentReconnects", defaults.MaxSilentReconnects),
            HeartbeatUrl = capture["HeartbeatUrl"],
            Games = (capture["Games"] ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            CaptureAll = capture.GetValue("CaptureAll", defaults.CaptureAll),
            UserAgent = capture["UserAgent"] ?? defaults.UserAgent,
        };
    }
}
