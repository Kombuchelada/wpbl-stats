namespace WpblStats.Core.Domain;

/// <summary>
/// A single-row counter bumped by any ingest that actually changes data. The web app
/// keys its output cache on the current value, so rendered pages stay cached until an
/// ingest cycle changes something — cross-process invalidation through the database,
/// which is the only channel the worker and web app share.
/// </summary>
public class DataVersion
{
    public int Id { get; set; }
    public long Value { get; set; }
}
