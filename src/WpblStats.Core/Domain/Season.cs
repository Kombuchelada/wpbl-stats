namespace WpblStats.Core.Domain;

public class Season
{
    public int Id { get; set; }

    /// <summary>Presto's opaque season id (e.g. <c>c9sgab9f9yx00z75</c>) — the upsert key.</summary>
    public required string ProviderId { get; set; }

    public string Name { get; set; } = "";

    /// <summary>
    /// The date the last regular-season game of this season was played — the boundary
    /// everything about phase rests on (ADR-0012, issue #211). Null until something says
    /// otherwise, which is the honest answer for a season nobody has read records for and
    /// nobody has curated: a classifier can tell a missing boundary apart from a date, and
    /// cannot tell it apart from a default.
    /// </summary>
    /// <remarks>
    /// <b>This is deliberately not the season end date the feed publishes.</b> Presto's
    /// season metadata gives 2026-11-15 for the inaugural season (docs/api-recon.md, beside
    /// <c>startDate</c> 2026-03-01 under the endpoint table) — the outer bound of the whole
    /// competition, two months past a Championship that finishes on the twenty-second of
    /// September. Gating on it would place every postseason game before the boundary,
    /// classify all eleven of them as regular season, and buy precisely nothing. It is not
    /// ingested and there is no column for it, so the way to reach for it by mistake is to
    /// add one; this is the note that says don't.
    /// <para>
    /// Where it does come from is <see cref="Curation.RegularSeasonBoundary"/>: the latest
    /// game date among the league's own game records tagged <c>regular-season</c>, with a
    /// curated judgement standing in until those records have been read. Stored rather than
    /// computed for the reason ADR-0012 gives — changing it is data and not a deploy — and
    /// stored on the season rather than in one place in code because a second season will
    /// end on a different day.
    /// </para>
    /// </remarks>
    public DateOnly? RegularSeasonEnd { get; set; }
}
