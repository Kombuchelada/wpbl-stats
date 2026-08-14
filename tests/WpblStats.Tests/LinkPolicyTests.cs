using System.Text.RegularExpressions;

namespace WpblStats.Tests;

/// <summary>
/// Two rules about links that the browser will not tell you about, because both fail
/// silently in the same way: the link looks right, and tapping it does nothing useful.
/// </summary>
public sealed class LinkPolicyTests
{
    /// <summary>
    /// Enhanced navigation cannot follow a link into another page's fragment: it fetches
    /// the target in a loop and never renders it, leaving the address bar changed and the
    /// old page on screen (measured with a real browser — a hundred requests for
    /// <c>/quarantine</c> in two and a half seconds, and the leaderboard still showing).
    /// A long-press "open in new tab" works, which is why it reads as a styling problem.
    ///
    /// Every deep link into <c>/quarantine</c> therefore opts out of enhanced navigation
    /// and lets the browser navigate, which also restores the scroll to the named section
    /// — the thing the deep link existed for.
    ///
    /// The attribute is Blazor's, not a test hook: <c>data-*</c> is reserved for tests by
    /// the styling rules, and this is the documented exception (docs/agents/styling.md).
    /// </summary>
    [Fact]
    public void EveryDeepLinkIntoQuarantine_OptsOutOfEnhancedNavigation()
    {
        foreach (var (path, source) in WebSources("*.razor"))
        foreach (var line in source.Split('\n'))
        {
            if (!line.Contains("QuarantineHref", StringComparison.Ordinal)) continue;
            Assert.True(line.Contains("data-enhance-nav=\"false\"", StringComparison.Ordinal),
                $"{path}: a link to QuarantineHref without data-enhance-nav=\"false\" — "
                + $"enhanced navigation loops on a cross-page fragment: {line.Trim()}");
        }
    }

    /// <summary>
    /// `title` is the attribute that looks like it discloses something and does not: no
    /// hover on a touch device, no keyboard route to it, and screen readers announce it
    /// only at raised verbosity. Anything said only there is said to nobody — put it in
    /// <c>.visually-hidden</c> text instead.
    ///
    /// Over the .cs files as well as the .razor ones: markup is emitted from both, and the
    /// league-lead cell hid a title in <c>Display.StatCell</c> for exactly that reason.
    ///
    /// There is no carve-out. <c>&lt;abbr&gt;</c> held the last one — the textbook use of
    /// the attribute, and still unreachable on a phone — until the pitch codes it wrapped
    /// were defined in a legend instead (#84).
    /// </summary>
    [Fact]
    public void NoMarkup_HidesMeaningInATitleAttribute()
    {
        foreach (var (path, source) in WebSources("*.razor", "*.cs"))
        foreach (var line in source.Split('\n'))
        {
            // The attribute itself, not one that merely ends in it: `data-title` is a
            // test hook and none of this rule's business.
            Assert.False(Regex.IsMatch(line, @"(?<![-\w])title=\\?"""),
                $"{path}: meaning in a title attribute — define it in a legend or use "
                + $".visually-hidden text: {line.Trim()}");
        }
    }

    private static IEnumerable<(string Path, string Source)> WebSources(params string[] patterns) =>
        patterns
            .SelectMany(pattern => Directory.EnumerateFiles(WebRoot, pattern, SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(path => (Path.GetRelativePath(WebRoot, path), File.ReadAllText(path)));

    private static string WebRoot { get; } = Path.GetFullPath(Path.Combine(
        Path.GetDirectoryName(typeof(LinkPolicyTests).Assembly.Location)!,
        "..", "..", "..", "..", "..", "src", "WpblStats.Web"));
}
