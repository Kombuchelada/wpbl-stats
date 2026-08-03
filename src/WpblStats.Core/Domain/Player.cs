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
}
