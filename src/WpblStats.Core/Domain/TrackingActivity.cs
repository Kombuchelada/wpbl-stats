namespace WpblStats.Core.Domain;

/// <summary>
/// One TrackMan measurement from a game's <c>tracking_activity</c> stream — a pitch
/// (release, spin, break, plate location) or a batted ball (exit speed, launch angle),
/// with a hit carrying the pitch that produced it too. Stored verbatim for a later
/// consumer; no page renders these yet.
/// </summary>
/// <remarks>
/// Rows accumulate rather than following the newest-snapshot-wins rule the rest of the
/// boxscore lives by: <c>boxscore.tracking_activity</c> embeds only the most recent 200
/// activities, arriving by reconciliation days after the game is final, so absence from the
/// newest snapshot is the cap at work, never a correction (api-recon, "TrackMan"). Which
/// snapshot is newer is settled by <see cref="SnapshotKey"/>, because reconciliation leaves
/// the provider's own clock untouched (api-recon caveat 20).
/// <para>
/// The cap is the embed's, not the data's: <c>/v1/games/{id}/activity</c> serves the
/// complete list, captured under <c>rest/activity/</c> and ingested from there too (#85),
/// so a game's rows now come from both prefixes at once. Accumulate-only is what made that
/// a strict gain rather than a migration — the complete list only ever adds. Which of the
/// two wrote a row is <see cref="SnapshotKey"/>'s to say, and ranking them is the capture
/// stamp's job rather than the whole key's (<c>ArchiveKeys.CompareCaptureOrder</c>).
/// </para>
/// </remarks>
public class TrackingActivity
{
    public int Id { get; set; }

    public int GameId { get; set; }
    public Game? Game { get; set; }

    /// <summary>The provider's activity key, <c>&lt;session id&gt;:&lt;play uuid&gt;</c> — the upsert key within a game.</summary>
    public string ActivityId { get; set; } = "";

    /// <summary>The tracking vendor, e.g. "trackman" — not the stats provider, which is Presto throughout.</summary>
    public string TrackingSource { get; set; } = "";

    public string SessionId { get; set; } = "";

    /// <summary>The provider's play uuid — not Presto's play sequence; joining to <see cref="Play"/> has no key.</summary>
    public string PlayId { get; set; } = "";

    /// <summary>How the activity reached the proxy, e.g. "rest_reconciliation".</summary>
    public string EventType { get; set; } = "";

    /// <summary>"pitch" or "hit" so far; the vocabulary is the provider's to grow.</summary>
    public string Kind { get; set; } = "";

    /// <summary>The provider's activity sequence. Not game order — ordering that matters uses <see cref="OccurredAt"/>.</summary>
    public int Sequence { get; set; }

    /// <summary>When the pitch or contact happened, on TrackMan's clock — the only actual (not scheduled) game time the feed exposes.</summary>
    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>Null on the activities the provider serves without game placement (about a quarter of them).</summary>
    public int? Inning { get; set; }
    public InningHalf? Half { get; set; }

    /// <summary>Presto player ids — the same key space as <see cref="Player.ProviderId"/>; empty when the provider omits them.</summary>
    public string PitcherProviderId { get; set; } = "";
    public string BatterProviderId { get; set; } = "";

    /// <summary>TrackMan's own player ids, a different key space from Presto's.</summary>
    public string TrackingPitcherId { get; set; } = "";
    public string TrackingBatterId { get; set; } = "";

    /// <summary>"Last, First" — the tracking feed's own format and spellings, which disagree with the boxscore's.</summary>
    public string PitcherName { get; set; } = "";
    public string BatterName { get; set; } = "";

    /// <summary>E.g. "Fastball", "Slider"; empty when the provider omits it.</summary>
    public string PitchType { get; set; } = "";

    /// <summary>E.g. "GroundBall", "FlyBall", "Undefined"; empty for pure pitches.</summary>
    public string HitType { get; set; } = "";

    // Pitch measurements, absent on hit-only activities.
    public double? ReleaseSpeed { get; set; }
    public double? SpinRateRpm { get; set; }
    public double? Extension { get; set; }
    public double? VerticalBreak { get; set; }
    public double? HorizontalBreak { get; set; }
    public double? PlateLocationHeight { get; set; }
    public double? PlateLocationSide { get; set; }

    // Contact measurements, present on hits and on pitches that were put in play.
    public double? ExitSpeed { get; set; }
    public double? LaunchAngleDeg { get; set; }
    public double? HorizontalAngleDeg { get; set; }
    public double? Distance { get; set; }

    /// <summary>Units as stated by the provider ("mph", "feet"), never assumed.</summary>
    public string SpeedUnit { get; set; } = "";
    public string DistanceUnit { get; set; } = "";

    /// <summary>
    /// The Archive key of the snapshot this row's values came from — a boxscore under
    /// <c>rest/boxscore/</c> or a page of the complete list under <c>rest/activity/</c>.
    /// Per row rather than per game: rows outlive the game's
    /// <see cref="Game.BoxscoreSnapshotKey"/> once the cap rolls their activity off the
    /// embed's list, and that key only ever names a boxscore.
    /// </summary>
    [Provenance]
    public string SnapshotKey { get; set; } = "";
}
