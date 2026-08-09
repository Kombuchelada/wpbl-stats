using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// Every stat table renders inside the StatTable scroll region, and every scroll
/// region is keyboard-reachable: role="region", a non-empty accessible label, and
/// tabindex="0". Without these the scrolled-off columns cannot be reached at all.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class StatTableTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    /// <summary>Pages that render at least this many stat tables.</summary>
    private static readonly (string Path, int Tables)[] PagesWithTables =
    [
        ("/", 2),                            // standings, schedule
        ("/leaders/batting", 1),
        ("/leaders/pitching", 1),
        ("/games/qk2oug9ikob2a1hl", 5),      // linescore + batting/pitching per team
        ("/players/v3d0akr1chosb9hc", 2),    // season batting + game log
        ("/teams/vhubhz8li07tmgq8", 4),      // batting, pitching, roster, schedule
        ("/styleguide", 1),                  // the sample stat table
    ];

    [Fact]
    public async Task EveryTable_RendersInsideALabelledKeyboardReachableScrollRegion()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);

        foreach (var (path, expectedTables) in PagesWithTables)
        {
            var html = await site.GetPageAsync(path);

            var tables = Regex.Matches(html, "<table").Count;
            Assert.True(tables >= expectedTables, $"{path}: expected at least {expectedTables} tables, found {tables}");

            var regions = Regex.Matches(html, """<div[^>]*role="region"[^>]*>""").Select(m => m.Value).ToList();
            Assert.Equal(tables, regions.Count);

            foreach (var region in regions)
            {
                var label = Regex.Match(region, "aria-label=\"([^\"]*)\"");
                Assert.True(label.Success && label.Groups[1].Value.Trim().Length > 0,
                    $"{path}: scroll region without a non-empty accessible label: {region}");
                Assert.Contains("tabindex=\"0\"", region);
            }
        }
    }

    /// <summary>
    /// A figure in a nineteen-column board means nothing without its column, and the
    /// browser's own header heuristics thin out exactly where the table is widest. The
    /// header cells say which column they are; the identity cell says which row it is.
    /// </summary>
    [Fact]
    public async Task EveryHeaderCell_DeclaresItsScope()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);

        foreach (var (path, _) in PagesWithTables)
        {
            var html = await site.GetPageAsync(path);
            // `<th(\s…)?>` rather than `<th[^>]*>`, which also matches <thead>.
            foreach (Match cell in Regex.Matches(html, """<th(?:\s[^>]*)?>"""))
                Assert.True(cell.Value.Contains("scope=\"col\"") || cell.Value.Contains("scope=\"row\""),
                    $"{path}: header cell without a scope: {cell.Value}");
        }
    }

    /// <summary>
    /// The caveat under a table is bound to it by <c>aria-describedby</c> rather than by
    /// sitting nearby, so it is announced on entering the table instead of after every
    /// figure it qualifies. A reference to an id that is not on the page is announced as
    /// nothing at all, and looks identical in the markup to one that works.
    /// </summary>
    [Fact]
    public async Task EveryDescribedByReference_ResolvesOnItsOwnPage()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);

        foreach (var (path, _) in PagesWithTables)
        {
            var html = await site.GetPageAsync(path);
            var ids = Regex.Matches(html, "\\bid=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToHashSet();

            foreach (Match reference in Regex.Matches(html, "aria-describedby=\"([^\"]+)\""))
            foreach (var id in reference.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                Assert.True(ids.Contains(id),
                    $"{path}: aria-describedby points at '{id}', which is not on the page.");
        }
    }

    /// <summary>
    /// `title` is the attribute that looks like it discloses something and does not: no
    /// hover on a touch device, no keyboard route to it, and screen readers announce it
    /// only at raised verbosity. The one place it is the right element is
    /// <c>&lt;abbr&gt;</c>, where it is the abbreviation's expansion — and even that is
    /// owed a better answer (#84).
    /// </summary>
    [Fact]
    public void NoMarkup_HidesMeaningInATitleAttribute()
    {
        var components = Path.Combine(
            Path.GetDirectoryName(typeof(StatTableTests).Assembly.Location)!,
            "..", "..", "..", "..", "..", "src", "WpblStats.Web", "Components");

        foreach (var file in Directory.EnumerateFiles(components, "*.razor", SearchOption.AllDirectories))
        foreach (var line in File.ReadLines(file))
        {
            if (!line.Contains("title=\"", StringComparison.Ordinal)) continue;
            Assert.True(line.Contains("<abbr", StringComparison.Ordinal),
                $"{Path.GetFileName(file)}: meaning in a title attribute — use .visually-hidden text: {line.Trim()}");
        }
    }
}
