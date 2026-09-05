namespace WpblStats.Core.Curation;

/// <summary>
/// The curated fix for a game's scheduled start, which the feed sends an hour early for
/// most of the season (docs/api-recon.md, caveat 22).
/// </summary>
/// <remarks>
/// The provider stores a start as a wall clock plus the event's time zone, and renders the
/// two into the instant it serves as <c>scheduled_start</c>. The zone is part of the venue
/// context somebody types in per event, and almost nobody did: unfilled entries carry
/// <c>America/New_York</c>, the provider's default, while every game of the inaugural
/// season is played at Robin Roberts Stadium in Springfield, Illinois — Central. So an
/// entry whose wall clock says 6:30 pm comes back as 22:30Z, an hour before first pitch.
///
/// The archive settles it against real play. The game of 2026-08-06 — Eastern-tagged,
/// scheduled 22:30Z — was captured across 29 unbroken snapshots from 22:44Z to 23:40Z with
/// no play logged in any of them; it first pitched around 23:38Z. The game of 2026-08-05 —
/// Central-tagged, scheduled 23:30Z — had three plays by 23:45Z, an ordinary half-inning
/// after its stated start. One entry was an hour out and the other was right, exactly as
/// their zone tags predict. Status is no use here and was not used: it flips to "In
/// Progress" three quarters of an hour before anyone pitches (api-recon caveat 23).
///
/// The league's own site then settles the whole schedule rather than two games of it: its
/// `wpbl_game` records publish `game_time` in `game_timezone`, and across the 33 entries
/// the feed carries, this correction agrees with them 33 times out of 33 where the feed's
/// own value agrees 4 times — the 4 whose entries name the venue's zone.
///
/// Unlike the name corrections, this one is applied at ingest rather than at display. None
/// of the three reasons that keep those at display holds here. A start is nothing's join
/// key and no derivation matches on it, where a corrupted name is the only link the feed
/// gives between a play and a roster entry. And the staleness that makes an ingest-time
/// name correction leave old rows behind doesn't arise: names come from boxscores, which
/// stop being captured once a game is final, while the schedule is re-served whole in every
/// games-index snapshot — capture writes one every few minutes and ingest reads each new
/// one, so every game's start is rewritten within a poll of this shipping, with no ledger
/// surgery and no backfill. Against that, a start is ordered on, described in a page's meta
/// tags, and read by anything asking when a game is, so one corrected value beats the
/// provider's literal one in every reader. The Archive keeps that literal one regardless,
/// and so does <see cref="Domain.Game.TimeZone"/>, which is the zone this read.
///
/// This is a curated fact about the inaugural season, not a general rule: it is right for
/// as long as the league plays every game in one Central-time stadium. A future season
/// somewhere else needs the venue zone to come from the venue.
/// </remarks>
public static class ScheduledStartCorrection
{
    /// <summary>Where the whole 2026 season and postseason is played (api-recon caveat 5).</summary>
    private const string VenueZoneId = "America/Chicago";

    /// <summary>
    /// When a game actually starts, given the instant the feed served and the time zone
    /// its schedule entry carried. A zone that doesn't resolve leaves the instant alone:
    /// it says nothing about which wall clock was meant, and a guess would be worse than
    /// the provider's own answer.
    /// </summary>
    public static DateTimeOffset? Instant(DateTimeOffset? scheduledStart, string providerTimeZone)
    {
        if (scheduledStart is not { } start)
            return null;

        if (!TimeZoneInfo.TryFindSystemTimeZoneById(providerTimeZone, out var provider))
            return start;

        // Not the same kind of failure as the one above, and not tolerated like it: a
        // venue zone that won't resolve is a host with no tz database, not a fact about
        // the feed, and shrugging it off would ingest every start an hour early with
        // nothing in the row to say so. Ingest is repeatable by definition (CONTEXT.md),
        // which it stops being the moment the answer depends on the machine.
        var venue = TimeZoneInfo.FindSystemTimeZoneById(VenueZoneId);

        // The wall clock is the fact the provider was given; the zone it rendered that
        // through is the part that was wrong, so re-stamp the one in the other. Handed
        // back on UTC, as the feed's own starts arrive and as the column stores them —
        // the venue's offset has done its work by then and is nothing to carry around.
        var wallClock = TimeZoneInfo.ConvertTime(start, provider).DateTime;
        return new DateTimeOffset(wallClock, venue.GetUtcOffset(wallClock)).ToUniversalTime();
    }

    /// <summary>
    /// The date a game is played on, in the zone it is played in — the same calendar day
    /// the league prints beside it, and the same one its own game record states as
    /// <c>game_date</c>.
    /// </summary>
    /// <remarks>
    /// Here because the venue's zone is here, rather than read a second time somewhere
    /// else: this is the same curated judgement as the correction above and it should
    /// change in one place. What needs it is phase classification, which compares a start
    /// against a boundary that is a date (<see cref="RegularSeasonBoundary"/>,
    /// <see cref="GamePhases"/>) — and a start is stored as an instant on UTC, where a
    /// 6:30 pm first pitch in Springfield is 23:30 and the same evening's game an hour
    /// later would be tomorrow. Thirty minutes of margin on the one comparison ADR-0012
    /// says is silent when it is wrong is not margin worth having.
    /// </remarks>
    public static DateOnly PlayedOn(DateTimeOffset start) =>
        DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(start, TimeZoneInfo.FindSystemTimeZoneById(VenueZoneId)).DateTime);
}
