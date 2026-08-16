namespace WpblStats.Core.Domain;

/// <summary>
/// The two figures a fielding line computes rather than stores, in one place because a
/// per-game line and a season line both need them and the interesting part is the rule
/// about zero — a player who never had a chance must field "—" and not a perfect 1.000,
/// or one inning at first outranks every shortstop in the league. That rule is worth
/// exactly one copy.
/// </summary>
public static class FieldingChances
{
    /// <summary>Total chances: everything that came her way, cleanly or not.</summary>
    public static int Total(int putouts, int assists, int errors) => putouts + assists + errors;

    /// <summary>Null when she had no chance at all — the caller renders that as "—".</summary>
    public static double? Percentage(int putouts, int assists, int errors)
    {
        var total = Total(putouts, assists, errors);
        return total == 0 ? null : (double)(putouts + assists) / total;
    }
}
