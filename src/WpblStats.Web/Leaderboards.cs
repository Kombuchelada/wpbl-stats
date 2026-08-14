namespace WpblStats.Web;

/// <summary>
/// One sortable leaderboard column: its query-parameter key, header text, sort
/// direction when first selected, sort value (null sorts last in either direction),
/// and rendered cell text.
/// </summary>
/// <param name="IsProse">
/// The column holds prose rather than a figure, so its cells read from the start
/// instead of ending where the column does (docs/agents/styling.md, "Tables"). A
/// board is figures throughout apart from the team it names, which is why this is
/// off by default.
/// </param>
public sealed record LeaderboardColumn<TRow>(
    string Key,
    string Header,
    bool DescendingByDefault,
    Func<TRow, IComparable?> Value,
    Func<TRow, string> Cell,
    bool IsProse = false);

public static class Leaderboards
{
    /// <summary>Legend abbreviations for a column set — every stat column after player and team.</summary>
    public static IReadOnlyList<string> LegendKeys<TRow>(IEnumerable<LeaderboardColumn<TRow>> columns) =>
        columns.Skip(2).Select(c => c.Header).ToList();

    /// <summary>Sorts with undefined values last, ties broken by the tiebreak key.</summary>
    public static IReadOnlyList<TRow> Sort<TRow>(
        IEnumerable<TRow> rows,
        LeaderboardColumn<TRow> column,
        bool descending,
        Func<TRow, string> tiebreak)
    {
        var withValues = rows.OrderBy(r => column.Value(r) is null ? 1 : 0);
        var sorted = descending
            ? withValues.ThenByDescending(r => column.Value(r))
            : withValues.ThenBy(r => column.Value(r));
        return sorted.ThenBy(tiebreak, StringComparer.Ordinal).ToList();
    }
}
