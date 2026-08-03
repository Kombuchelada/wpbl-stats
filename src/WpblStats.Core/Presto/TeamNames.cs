namespace WpblStats.Core.Presto;

/// <summary>
/// The feed mixes real franchise names ("Los Angeles Queens") with Presto's internal
/// "&lt;City&gt; WPBL" form for the same team id, and occasionally blanks
/// (see docs/api-recon.md, "Team naming is inconsistent across records").
/// </summary>
public static class TeamNames
{
    public static bool IsPlaceholder(string name) =>
        name.Length == 0 || name.EndsWith(" WPBL", StringComparison.Ordinal);

    /// <summary>A real name beats a placeholder; a placeholder only fills a blank.</summary>
    public static bool ShouldReplace(string current, string incoming)
    {
        if (incoming.Length == 0)
            return false;
        if (!IsPlaceholder(incoming))
            return true;
        return current.Length == 0;
    }
}
