namespace WpblStats.Core.Curation;

/// <summary>
/// Which of the two sources decides when a game starts. Both ingestors write
/// <see cref="Domain.Game.ScheduledStart"/> — the games index every poll, the league's
/// game records once a day — so the precedence lives here rather than in either of them,
/// where the two would drift into disagreeing about the same column.
/// </summary>
public static class GameStart
{
    /// <summary>
    /// The league's own statement of the start when there is one, and the corrected feed
    /// value otherwise.
    /// </summary>
    /// <remarks>
    /// The league wins because it is the party that decides what time the game is, and it
    /// publishes the wall clock together with the zone it is meant in — the pair the feed
    /// splits and reassembles wrongly (api-recon caveat 22). The two agree on 33 of the 33
    /// entries the feed carries, so this is not a correction so much as retiring a guess:
    /// <see cref="ScheduledStartCorrection"/> assumes every game is played in one Central
    /// stadium, which is true of the inaugural season and is not a rule. It stays as the
    /// fallback, for a game the league has no record of and for the days before the day's
    /// records are captured.
    /// </remarks>
    /// <param name="leagueStart">The instant from the league's own game record, if any.</param>
    /// <param name="providerStart">The feed's <c>scheduled_start</c>, as served.</param>
    /// <param name="providerTimeZone">The zone the feed rendered that instant through.</param>
    public static DateTimeOffset? Resolve(
        DateTimeOffset? leagueStart, DateTimeOffset? providerStart, string providerTimeZone) =>
        leagueStart ?? ScheduledStartCorrection.Instant(providerStart, providerTimeZone);

    /// <summary>
    /// The same precedence applied where the feed's raw value is not to hand: the league's
    /// start when it has one, and whatever the column already holds otherwise.
    /// </summary>
    /// <remarks>
    /// This is what the league-record ingest can honestly do. It reads a row whose
    /// <c>ScheduledStart</c> is already the *corrected* feed value rather than the served
    /// one, and <see cref="ScheduledStartCorrection"/> is not idempotent — running it a
    /// second time would move the start another hour. So the winning half of
    /// <see cref="Resolve"/> is applied and the losing half is left to the next games-index
    /// snapshot, which does hold the raw value. Both halves live here so that neither
    /// ingestor encodes a rule about this column on its own.
    /// </remarks>
    public static DateTimeOffset? Prefer(DateTimeOffset? leagueStart, DateTimeOffset? current) =>
        leagueStart ?? current;
}
