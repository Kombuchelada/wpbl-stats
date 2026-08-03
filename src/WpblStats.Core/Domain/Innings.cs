namespace WpblStats.Core.Domain;

/// <summary>
/// Converts between outs recorded and the provider's baseball-thirds innings-pitched
/// notation ("2.2" = 2 innings and 2 outs).
/// </summary>
public static class Innings
{
    /// <summary>Parses "2.2" to 8 outs; an empty or malformed string is 0.</summary>
    public static int ToOuts(string inningsPitched)
    {
        var parts = inningsPitched.Split('.');
        if (!int.TryParse(parts[0], out var whole))
            return 0;
        var thirds = parts.Length > 1 && int.TryParse(parts[1], out var t) ? t : 0;
        return whole * 3 + thirds;
    }

    public static string FromOuts(int outs) => $"{outs / 3}.{outs % 3}";
}
