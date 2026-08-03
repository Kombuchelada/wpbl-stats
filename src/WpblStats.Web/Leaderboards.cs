namespace WpblStats.Web;

/// <summary>
/// One sortable leaderboard column: its query-parameter key, header text, sort
/// direction when first selected, sort value (null sorts last in either direction),
/// and rendered cell text.
/// </summary>
public sealed record LeaderboardColumn<TRow>(
    string Key,
    string Header,
    bool DescendingByDefault,
    Func<TRow, IComparable?> Value,
    Func<TRow, string> Cell);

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
