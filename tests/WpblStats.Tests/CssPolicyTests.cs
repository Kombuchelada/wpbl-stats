using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The styling policy suite: invariants from docs/agents/styling.md, asserted over the
/// stylesheets exactly as the site serves them. Stylesheet links are discovered from the
/// rendered page, so a stylesheet added later is automatically subject to these rules.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class CssPolicyTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string LaNyBoxscore = "boxscore-8alsgvzc90ypwphl-20260803T164856Z.json";

    /// <summary>Every page type, one representative URL each.</summary>
    private static readonly string[] PageTypes =
    [
        "/",
        "/leaders/batting",
        "/leaders/pitching",
        "/games/qk2oug9ikob2a1hl",
        "/players/v3d0akr1chosb9hc",
        "/teams/vhubhz8li07tmgq8",
        "/quarantine",
    ];

    /// <summary>The cascade order declared in tokens.css — the closed set of layer names.</summary>
    private static readonly string[] DeclaredLayers =
        ["reset", "tokens", "base", "layout", "components", "utilities"];

    [Fact]
    public async Task EveryStylesheetLink_OnEveryPageType_ResolvesTo200()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        await site.IngestBoxscoreAsync(LaNyBoxscore);

        foreach (var path in PageTypes)
        {
            // GetStylesheetsAsync throws on any non-success stylesheet response.
            var stylesheets = await site.GetStylesheetsAsync(path);
            Assert.NotEmpty(stylesheets);
        }
    }

    [Fact]
    public async Task EveryRule_SitsInsideADeclaredLayer()
    {
        foreach (var sheet in await HandAuthoredStylesheetsAsync())
        {
            var css = StripComments(sheet.Body);
            var index = 0;
            while (index < css.Length)
            {
                if (char.IsWhiteSpace(css[index]))
                {
                    index++;
                    continue;
                }

                Assert.True(css[index] == '@' && css.Substring(index).StartsWith("@layer"),
                    $"{sheet.Href}: top-level content outside an @layer block near \"{Excerpt(css, index)}\"");

                var openBrace = css.IndexOfAny([';', '{'], index);
                Assert.True(openBrace > 0, $"{sheet.Href}: unterminated @layer near \"{Excerpt(css, index)}\"");

                var names = css[(index + "@layer".Length)..openBrace]
                    .Split(',').Select(n => n.Trim()).Where(n => n.Length > 0);
                foreach (var name in names)
                    Assert.Contains(name, DeclaredLayers);

                index = css[openBrace] == ';' ? openBrace + 1 : SkipBlock(css, openBrace);
            }
        }
    }

    [Fact]
    public async Task NoRule_UsesImportant()
    {
        foreach (var sheet in await HandAuthoredStylesheetsAsync())
            Assert.DoesNotContain("!important", StripComments(sheet.Body), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NoSelector_ReferencesADataAttribute()
    {
        // data-* attributes are test hooks; class is for styling. A "[data-" anywhere in
        // the CSS means a selector is riding on a test hook.
        foreach (var sheet in await HandAuthoredStylesheetsAsync())
            Assert.DoesNotContain("[data-", StripComments(sheet.Body), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The hand-authored stylesheets, discovered from the home page. The generated CSS
    /// isolation bundle is exempt: docs/agents/styling.md carves out the one surviving
    /// scoped file (#blazor-error-ui) as outside the layer model.
    /// </summary>
    private async Task<IReadOnlyList<SiteHarness.Stylesheet>> HandAuthoredStylesheetsAsync()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        var stylesheets = (await site.GetStylesheetsAsync("/"))
            .Where(s => !s.Href.Contains("styles.css"))
            .ToList();
        Assert.NotEmpty(stylesheets);
        return stylesheets;
    }

    private static string StripComments(string css) =>
        Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);

    /// <summary>Index just past the matching close brace of the block opening at <paramref name="openBrace"/>.</summary>
    private static int SkipBlock(string css, int openBrace)
    {
        var depth = 0;
        for (var i = openBrace; i < css.Length; i++)
        {
            if (css[i] == '{') depth++;
            else if (css[i] == '}' && --depth == 0) return i + 1;
        }
        Assert.Fail($"Unbalanced braces near \"{Excerpt(css, openBrace)}\"");
        return css.Length;
    }

    private static string Excerpt(string css, int index) =>
        css[index..Math.Min(css.Length, index + 60)].ReplaceLineEndings(" ");
}
