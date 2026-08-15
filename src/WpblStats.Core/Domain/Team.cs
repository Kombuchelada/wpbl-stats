namespace WpblStats.Core.Domain;

public class Team
{
    public int Id { get; set; }

    /// <summary>Presto's opaque team id — the upsert key within a season.</summary>
    public required string ProviderId { get; set; }

    public int SeasonId { get; set; }
    public Season? Season { get; set; }

    /// <summary>
    /// Display name. The feed is inconsistent ("New York Heights" vs "New York WPBL") and
    /// sometimes blank — identity always keys on <see cref="ProviderId"/>, never on name.
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// The league's WordPress post id for this team, joined on its published
    /// <c>stats_team_id</c>. It is what a league game record means by "away_team", so it
    /// is what turns that record's date into an exact match against a game (issue #76).
    /// </summary>
    public string LeaguePostId { get; set; } = "";

    /// <summary>
    /// The league's own two- or three-letter abbreviation. Not a naming authority the way
    /// the player directory is: the record's name is the city alone ("New York") where the
    /// feed gives the full club name, so <see cref="Name"/> keeps coming from the feed.
    /// </summary>
    public string Abbreviation { get; set; } = "";

    /// <summary>
    /// The club's official colours, as hex. Stored and rendered nowhere: putting team
    /// colour on a stat page is a design decision (ADR-0004), not an ingest one.
    /// </summary>
    public string PrimaryColor { get; set; } = "";

    public string SecondaryColor { get; set; } = "";

    /// <summary>
    /// The club's logo on the league's CDN — the feed's own word for it, rendered by the
    /// web layer as the club's <c>crest</c>. Hotlinked wherever it renders, never copied —
    /// the same posture the player portraits take (issue #33, #74). Empty for a club with
    /// no logo published, and a logo can be withdrawn between one capture and the next, so
    /// every render of it carries a designed empty state.
    /// </summary>
    public string LogoUrl { get; set; } = "";

    /// <summary>The team's page on the league's own site.</summary>
    public string LeagueProfileUrl { get; set; } = "";
}
