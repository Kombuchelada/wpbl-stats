using WpblStats.Core.League;

namespace WpblStats.Core.Curation;

/// <summary>
/// When a season's regular season ended. Two ingestors write
/// <see cref="Domain.Season.RegularSeasonEnd"/> — the league's game records once a day,
/// which is where the answer actually comes from, and the games index every poll, which
/// carries the curated stand-in for the days before those records have been read — so the
/// rule lives here rather than in either of them, beside <see cref="GameStart"/> and for
/// the same reason (ADR-0012, issue #211).
/// </summary>
/// <remarks>
/// The boundary is the one place in ADR-0012's decision where being wrong is silent. Every
/// other signal it classifies a game by is a flag a provider either sets or does not; this
/// one is a date, and a date that is a day early moves a regular-season game into the
/// postseason with nothing anywhere to disagree. So it is derived from the league's own
/// record of which games were regular season, rather than from anything computed, inferred
/// or typed — and where it cannot be derived it degrades to a judgement somebody wrote
/// down, which is a thing a reader of this file can check, and not to a default.
/// <para>
/// What it is emphatically not derived from is the feed's own season end date;
/// <see cref="Domain.Season.RegularSeasonEnd"/> carries that warning, because the column is
/// where somebody would reach for it.
/// </para>
/// </remarks>
public static class RegularSeasonBoundary
{
    /// <summary>
    /// The league's <c>game_type</c> term for a game that counts towards the table
    /// (docs/api-recon.md § "The league's game_type taxonomy"). Its four siblings —
    /// <c>playoffs</c>, <c>championship</c>, <c>postseason</c>, <c>exhibition</c> — are
    /// every other thing a game can be, so naming the one is safer than excluding the four:
    /// a term the league invents next season is then outside the regular season by default,
    /// which is the direction it is cheap to be wrong in.
    /// </summary>
    private const string RegularSeasonTerm = "regular-season";

    /// <summary>
    /// The boundary as recorded by hand, for a season whose league records have not been
    /// read. One entry per season, keyed on Presto's season id: this is a judgement about a
    /// named season and never a fallback date for seasons in general.
    /// </summary>
    private static readonly Judgement[] Curations =
    [
        // The inaugural season. Thirty games, 2026-08-01 to 2026-09-06, and the postseason
        // opens on the ninth — the schedule is a closed block that had already been played
        // out when this was written, so the date is not a forecast. It agrees exactly with
        // what Derive returns from the league's records of 2026-08-10, which is the point:
        // the stand-in and the derivation are two readings of one fact, and the day they
        // disagree is the day the league changed its own schedule.
        new("c9sgab9f9yx00z75", new DateOnly(2026, 9, 6)),
    ];

    /// <summary>
    /// The last day of regular-season play according to the league's own game records: the
    /// latest date among those it filed under <c>regular-season</c>. Records tagged
    /// anything else, and records tagged nothing at all, are not dates of regular-season
    /// games and cannot extend the boundary — which is what keeps a collection that already
    /// runs a month past the season from dragging it along.
    /// </summary>
    /// <returns>
    /// Null when no record carries the term, which is a collection that has not been read
    /// rather than a season with no games in it. The caller leaves the column alone.
    /// </returns>
    public static DateOnly? Derive(IEnumerable<LeagueGameRecord> records) =>
        records
            .Where(record => record.GameTypes.Contains(RegularSeasonTerm, StringComparer.Ordinal))
            .Select(record => record.Date)
            .Where(date => date is not null)
            .Max();

    /// <summary>The recorded judgement for a season, or null for one nobody has judged.</summary>
    public static DateOnly? Curated(string seasonProviderId)
    {
        foreach (var curation in Curations)
        {
            if (string.Equals(curation.SeasonProviderId, seasonProviderId, StringComparison.Ordinal))
                return curation.RegularSeasonEnd;
        }

        return null;
    }

    private readonly record struct Judgement(string SeasonProviderId, DateOnly RegularSeasonEnd);
}
