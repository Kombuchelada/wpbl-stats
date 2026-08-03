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

    /// <summary>The raw inner markup of each cell in a table row, in document order.</summary>
    public static IReadOnlyList<string> RawCells(string row) =>
        Regex.Matches(row, "<td[^>]*>(.*?)</td>", RegexOptions.Singleline)
            .Select(m => m.Groups[1].Value.Trim())
            .ToList();

    /// <summary>The decoded text of each cell in a table row, in document order. Markup inside a cell (e.g. a link) is stripped to its text.</summary>
    public static IReadOnlyList<string> Cells(string row) =>
        Regex.Matches(row, "<td[^>]*>(.*?)</td>", RegexOptions.Singleline)
            .Select(m => WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, "<[^>]+>", "")).Trim())
            .ToList();
}
