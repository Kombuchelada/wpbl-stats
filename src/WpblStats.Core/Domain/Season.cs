namespace WpblStats.Core.Domain;

public class Season
{
    public int Id { get; set; }

    /// <summary>Presto's opaque season id (e.g. <c>c9sgab9f9yx00z75</c>) — the upsert key.</summary>
    public required string ProviderId { get; set; }

    public string Name { get; set; } = "";
}
