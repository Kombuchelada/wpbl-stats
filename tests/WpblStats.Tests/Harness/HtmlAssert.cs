using System.Net;
using System.Text.RegularExpressions;

namespace WpblStats.Tests.Harness;

/// <summary>Assertions over server-rendered page markup.</summary>
public static class HtmlAssert
{
    /// <summary>The single table row carrying the given data attribute value.</summary>
    public static string TableRow(string html, string attribute, string value)
    {
        var match = Regex.Match(html, $"""<tr[^>]*{attribute}="{value}".*?</tr>""", RegexOptions.Singleline);
        Assert.True(match.Success, $"No table row found with {attribute}=\"{value}\"");
        return match.Value;
    }

    /// <summary>The single table row carrying the given valueless data attribute.</summary>
    public static string TableRow(string html, string attribute)
    {
        var match = Regex.Match(html, $"""<tr[^>]*{attribute}[\s>].*?</tr>""", RegexOptions.Singleline);
        Assert.True(match.Success, $"No table row found with {attribute}");
        return match.Value;
    }

    /// <summary>
    /// How many games a page lists. Counted from the row hook rather than from a table, so
    /// a test about which entries the site renders says the number and not the markup
    /// (issue #16, #110).
    /// </summary>
    public static int GameRowCount(string html) => Regex.Matches(html, "data-game-id=").Count;

    /// <summary>The single table carrying the given data attribute value.</summary>
    public static string Table(string html, string attribute, string value)
    {
        var match = Regex.Match(html, $"""<table[^>]*{attribute}="{value}".*?</table>""", RegexOptions.Singleline);
        Assert.True(match.Success, $"No table found with {attribute}=\"{value}\"");
        return match.Value;
    }

    /// <summary>The single table carrying the given valueless data attribute.</summary>
    public static string Table(string html, string attribute)
    {
        var match = Regex.Match(html, $"""<table[^>]*{attribute}[\s>].*?</table>""", RegexOptions.Singleline);
        Assert.True(match.Success, $"No table found with {attribute}");
        return match.Value;
    }

    // A row's identity cell is a <th scope="row">, not a <td> — see docs/agents/styling.md.
    // Matching only <td> would drop it and silently shift every index a caller reads by
    // position, which is how these helpers are used everywhere.
    private const string CellPattern = """<t([dh])(?:\s[^>]*)?>(.*?)</t\1>""";

    // Callers pass either one row or a whole table. Now that <th> counts as a cell, a whole
    // table would otherwise lead with its column headers — so the head comes off first.
    private static IEnumerable<Match> CellsIn(string markup) =>
        Regex.Matches(
            Regex.Replace(markup, "<thead.*?</thead>", "", RegexOptions.Singleline),
            CellPattern, RegexOptions.Singleline);

    /// <summary>The raw inner markup of each body cell, in document order, including the row header.</summary>
    public static IReadOnlyList<string> RawCells(string row) =>
        CellsIn(row).Select(m => m.Groups[2].Value.Trim()).ToList();

    /// <summary>The decoded text of each body cell, in document order, including the row header. Markup inside a cell (e.g. a link) is stripped to its text.</summary>
    public static IReadOnlyList<string> Cells(string row) =>
        CellsIn(row)
            .Select(m => WebUtility.HtmlDecode(Regex.Replace(m.Groups[2].Value, "<[^>]+>", "")).Trim())
            .ToList();
}
