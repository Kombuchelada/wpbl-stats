namespace WpblStats.Core.Domain;

public class Player
{
    public int Id { get; set; }

    /// <summary>Presto's opaque player id — the upsert key.</summary>
    public required string ProviderId { get; set; }

    public string Name { get; set; } = "";
}
