namespace WpblStats.Core.Domain;

public class Player
{
    public int Id { get; set; }

    /// <summary>Presto's opaque player id — the upsert key.</summary>
    public required string ProviderId { get; set; }

    public string Name { get; set; } = "";

    /// <summary>Bio fields from boxscore rosters; empty until a boxscore provides them.</summary>
    public string Uniform { get; set; } = "";
    public string Bats { get; set; } = "";
    public string Throws { get; set; } = "";

    // ---- The league's own records -------------------------------------------------
    // Everything below comes from the league's WordPress player directory, joined on
    // the Presto id (issue #33) — a different source, on a different host, on a daily
    // cadence. They are named apart from the feed's fields rather than merged into
    // them so a page can always say which source it is showing, and so a WordPress
    // outage degrades to empty strings instead of overwriting the feed's facts.

    /// <summary>
    /// Her name as the league spells it — the naming authority the feed is not, since
    /// the feed mangles diacritics and misspells others outright (docs/api-recon.md
    /// caveats 7 and 17). Empty for a player the directory has no record of.
    /// </summary>
    public string LeagueName { get; set; } = "";

    /// <summary>Hotlinked from the league's CDN; we hold no copy (issue #33).</summary>
    public string PortraitUrl { get; set; } = "";

    /// <summary>Prose, and only half the roster has any — upstream, not fixable here.</summary>
    public string Bio { get; set; } = "";

    public DateOnly? Birthdate { get; set; }

    public string HometownCity { get; set; } = "";
    public string HometownState { get; set; } = "";
    public string HometownCountry { get; set; } = "";

    /// <summary>The league's roster jersey, which outlives any one boxscore's uniform.</summary>
    public string LeagueJersey { get; set; } = "";

    public string PrimaryPosition { get; set; } = "";

    /// <summary>Her page on the league's site — the credit a hotlinked portrait owes.</summary>
    public string LeagueProfileUrl { get; set; } = "";

    public string Instagram { get; set; } = "";
    public string Twitter { get; set; } = "";
    public string TikTok { get; set; } = "";
    public string YouTube { get; set; } = "";
}
