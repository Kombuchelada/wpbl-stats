using WpblStats.Core.Domain;

namespace WpblStats.Core.Curation;

/// <summary>
/// Which phase of a season a game belongs to. Three signals decide it and the order they
/// are read in is the whole of the design (ADR-0012, issue #212): the two the provider
/// sends first, and the date behind them.
/// </summary>
/// <remarks>
/// It lives here beside <see cref="GameStart"/> for the reason that one gives — a column
/// two sources both have an opinion about needs the precedence written down in one place
/// rather than in whichever ingestor got there first. What is different about this one is
/// that neither source has ever expressed the opinion: across all fifty-nine games in the
/// live feed and all fifteen games-index fixtures in the repo, every game reads
/// <c>game_type: "regular"</c>, <c>eventTypeCode: "regular"</c> and
/// <c>eventType.isPostSeason: false</c>, the eleven postseason fixtures included. So the
/// flags are the authority and the date is what carries the site through their absence,
/// which is the state it expects to be in.
/// <para>
/// The resulting phase is the site's own reading and not either provider's field, which is
/// why it is <see cref="GamePhase"/> and not a copy of a string — see the remarks on the
/// enum, and <b>Superseded entry</b> in CONTEXT.md for the same relation to the Archive.
/// </para>
/// </remarks>
public static class GamePhases
{
    /// <summary>
    /// The one <c>game_type</c> the feed has ever emitted. Named rather than excluded, as
    /// <see cref="RegularSeasonBoundary"/> names its term for the same reason: a word the
    /// provider invents next season is then not a regular-season game by default, which is
    /// the direction it is cheap to be wrong in.
    /// </summary>
    private const string RegularSeasonGameType = "regular";

    /// <summary>
    /// The phase a game belongs to, from what the provider said and when the game is
    /// scheduled.
    /// </summary>
    /// <remarks>
    /// The order matters in one direction only. A flag can move a game out of the regular
    /// season and a date can too; nothing moves a game back in. That asymmetry is what
    /// makes the date safe to use at all — it is a backstop under the flags rather than a
    /// ceiling over them, so a provider that starts telling the truth on the ninth of
    /// September is believed immediately, and one that never does costs nothing.
    /// <para>
    /// <see cref="GamePhase.Exhibition"/> is unreachable from here, deliberately. The
    /// league's taxonomy carries the term with zero posts under it and the feed's
    /// <c>game_type</c> has exactly one value, so there is no vocabulary to read an
    /// exhibition out of: a second word from the feed is read as the postseason, because
    /// the postseason is the only other thing this league has scheduled. What would make
    /// it reachable is the thing that is out of scope until a bracket is built — reading
    /// the league's <c>game_type</c> terms per game, which needs a join that is empty
    /// until each game goes final (caveat 2).
    /// </para>
    /// </remarks>
    /// <param name="isPostSeason">Presto's <c>presto_data.eventType.isPostSeason</c>.</param>
    /// <param name="gameType">Presto's top-level <c>game_type</c>.</param>
    /// <param name="scheduledStart">
    /// When the game starts, as <see cref="GameStart.Resolve"/> settled it — the league's
    /// own instant where there is one and the corrected feed value otherwise, never the
    /// value the feed served, which is an hour early on most entries (caveat 22).
    /// </param>
    /// <param name="regularSeasonEnd">
    /// The stored boundary (<see cref="Domain.Season.RegularSeasonEnd"/>). Null for a
    /// season whose records have not been read and whom nobody has curated, in which case
    /// there is no backstop and only a flag can say anything — which is the honest answer,
    /// and the reason that column is nullable rather than defaulted.
    /// </param>
    public static GamePhase Classify(
        bool isPostSeason,
        string gameType,
        DateTimeOffset? scheduledStart,
        DateOnly? regularSeasonEnd)
    {
        // A different word, not the absence of one. An entry the provider served with its
        // fields stripped — the blank-record ghost, caveat 3 — has nothing to say about
        // its phase, and reading its silence as a second word would move a real game into
        // the postseason on the strength of a field that was not sent.
        if (isPostSeason ||
            (gameType.Length > 0 &&
             !string.Equals(gameType, RegularSeasonGameType, StringComparison.Ordinal)))
            return GamePhase.Postseason;

        // Past the boundary, not on it: the boundary is the date the last regular-season
        // game was played, so a game that day is the last regular-season game and not the
        // first postseason one.
        if (scheduledStart is { } start && regularSeasonEnd is { } boundary &&
            ScheduledStartCorrection.PlayedOn(start) > boundary)
            return GamePhase.Postseason;

        return GamePhase.RegularSeason;
    }
}
