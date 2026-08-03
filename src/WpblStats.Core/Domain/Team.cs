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
}
