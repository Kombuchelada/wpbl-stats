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
        "/about",
        "/leaders/batting",
        "/leaders/pitching",
        "/games/qk2oug9ikob2a1hl",
        "/players/v3d0akr1chosb9hc",
        "/teams/vhubhz8li07tmgq8",
        "/quarantine",
        "/styleguide",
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

    [Fact]
    public async Task EveryMediaQuery_IsMinWidthInEm_AtADocumentedBreakpoint()
    {
        // The two documented breakpoints (docs/agents/styling.md) — a closed set.
        // Preference queries are the styling system's own mechanism for themes and
        // reduced motion; only viewport queries are constrained to the breakpoints.
        string[] allowedPreferences = ["(prefers-color-scheme: dark)", "(prefers-reduced-motion: reduce)"];

        foreach (var sheet in await HandAuthoredStylesheetsAsync())
            foreach (Match query in Regex.Matches(StripComments(sheet.Body), @"@media\s*([^{]+)"))
            {
                var condition = query.Groups[1].Value.Trim();
                if (allowedPreferences.Contains(condition)) continue;
                Assert.True(Regex.IsMatch(condition, @"^\(min-width:\s*(?:40|64)em\)$"),
                    $"{sheet.Href}: @media condition \"{condition}\" is not min-width in em at 40em/64em");
            }
    }

    [Fact]
    public async Task NoColourLiteral_AppearsOutsideTheTokenStylesheet()
    {
        // Hex, rgb()/hsl() functions, and CSS named colours. transparent and
        // currentColor are keywords that defer to the cascade, not literals.
        foreach (var sheet in await HandAuthoredStylesheetsAsync())
        {
            if (IsTokenSheet(sheet)) continue;
            var css = StripComments(sheet.Body);

            Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b", css);
            Assert.DoesNotMatch(@"\b(?:rgb|hsl|hwb|lab|lch|oklab|oklch|color)a?\(", css);

            // Named colours are scanned in declaration values only — an element
            // selector like `canvas` is not a colour.
            foreach (Match declaration in Regex.Matches(css, @":\s*([^;{}]+)"))
                foreach (var name in NamedColours)
                    Assert.False(
                        Regex.IsMatch(declaration.Groups[1].Value, $@"(?<![\w-]){name}(?![\w-])", RegexOptions.IgnoreCase),
                        $"{sheet.Href}: named colour \"{name}\" outside tokens.css in \"{declaration.Value.Trim()}\"");
        }
    }

    /// <summary>
    /// The documented foreground/background role pairs, asserted at WCAG AA (4.5:1) in
    /// both palettes. This is the styling check most likely to catch a real defect —
    /// dark-mode contrast is precisely what eyes miss.
    /// </summary>
    private static readonly (string Foreground, string Background)[] ContrastPairs =
    [
        ("--text", "--bg"),
        ("--text-muted", "--bg"),
        ("--link", "--bg"),
        ("--accent", "--bg"),
        ("--text", "--surface"),
        ("--text", "--surface-alt"),
        ("--text-muted", "--surface-alt"),
        ("--danger-text", "--danger-bg"),
    ];

    [Fact]
    public async Task DocumentedTokenPairs_ClearWcagAA_InBothPalettes()
    {
        var tokens = (await HandAuthoredStylesheetsAsync()).Single(IsTokenSheet);
        var css = StripComments(tokens.Body);

        var darkBlockStart = css.IndexOf("@media (prefers-color-scheme: dark)", StringComparison.Ordinal);
        Assert.True(darkBlockStart >= 0, "tokens.css declares no dark palette");
        var darkBlock = css[darkBlockStart..SkipBlock(css, css.IndexOf('{', darkBlockStart))];

        var light = ParseCustomProperties(css.Remove(darkBlockStart, darkBlock.Length));
        var dark = ParseCustomProperties(darkBlock);

        foreach (var (palette, overrides) in new[] { ("light", new Dictionary<string, string>()), ("dark", dark) })
            foreach (var (fg, bg) in ContrastPairs)
            {
                var contrast = Contrast(Resolve(fg, overrides, light), Resolve(bg, overrides, light));
                Assert.True(contrast >= 4.5,
                    $"{fg} on {bg} is {contrast:F2}:1 in the {palette} palette — below WCAG AA (4.5:1)");
            }
    }

    private static bool IsTokenSheet(SiteHarness.Stylesheet sheet) =>
        Regex.IsMatch(sheet.Href, @"css/tokens(\.[a-z0-9]+)?\.css$");

    private static Dictionary<string, string> ParseCustomProperties(string css) =>
        Regex.Matches(css, @"(--[\w-]+)\s*:\s*([^;]+);")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.Trim());

    /// <summary>Resolves a token to a hex value, following var() chains, overrides first.</summary>
    private static string Resolve(string token, IReadOnlyDictionary<string, string> overrides, IReadOnlyDictionary<string, string> baseline)
    {
        var value = token;
        for (var hops = 0; hops < 10; hops++)
        {
            var reference = Regex.Match(value, @"^(?:var\()?(--[\w-]+)\)?$");
            if (!reference.Success) return value;
            var name = reference.Groups[1].Value;
            value = overrides.TryGetValue(name, out var overridden) ? overridden
                : baseline.TryGetValue(name, out var inherited) ? inherited
                : throw new InvalidOperationException($"Token {name} is not defined");
        }
        throw new InvalidOperationException($"var() chain from {token} did not terminate");
    }

    private static double Contrast(string hexA, string hexB)
    {
        var (a, b) = (Luminance(hexA), Luminance(hexB));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Luminance(string hex)
    {
        Assert.Matches("^#[0-9a-fA-F]{6}$", hex);
        double Channel(int offset)
        {
            var c = Convert.ToInt32(hex.Substring(offset, 2), 16) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    /// <summary>The CSS named colours (Color Module Level 4), plus the system colour keywords most likely to sneak in.</summary>
    private static readonly string[] NamedColours =
    [
        "aliceblue", "antiquewhite", "aqua", "aquamarine", "azure", "beige", "bisque", "black",
        "blanchedalmond", "blue", "blueviolet", "brown", "burlywood", "cadetblue", "chartreuse",
        "chocolate", "coral", "cornflowerblue", "cornsilk", "crimson", "cyan", "darkblue",
        "darkcyan", "darkgoldenrod", "darkgray", "darkgreen", "darkgrey", "darkkhaki",
        "darkmagenta", "darkolivegreen", "darkorange", "darkorchid", "darkred", "darksalmon",
        "darkseagreen", "darkslateblue", "darkslategray", "darkslategrey", "darkturquoise",
        "darkviolet", "deeppink", "deepskyblue", "dimgray", "dimgrey", "dodgerblue", "firebrick",
        "floralwhite", "forestgreen", "fuchsia", "gainsboro", "ghostwhite", "gold", "goldenrod",
        "gray", "green", "greenyellow", "grey", "honeydew", "hotpink", "indianred", "indigo",
        "ivory", "khaki", "lavender", "lavenderblush", "lawngreen", "lemonchiffon", "lightblue",
        "lightcoral", "lightcyan", "lightgoldenrodyellow", "lightgray", "lightgreen", "lightgrey",
        "lightpink", "lightsalmon", "lightseagreen", "lightskyblue", "lightslategray",
        "lightslategrey", "lightsteelblue", "lightyellow", "lime", "limegreen", "linen",
        "magenta", "maroon", "mediumaquamarine", "mediumblue", "mediumorchid", "mediumpurple",
        "mediumseagreen", "mediumslateblue", "mediumspringgreen", "mediumturquoise",
        "mediumvioletred", "midnightblue", "mintcream", "mistyrose", "moccasin", "navajowhite",
        "navy", "oldlace", "olive", "olivedrab", "orange", "orangered", "orchid",
        "palegoldenrod", "palegreen", "paleturquoise", "palevioletred", "papayawhip",
        "peachpuff", "peru", "pink", "plum", "powderblue", "purple", "rebeccapurple", "red",
        "rosybrown", "royalblue", "saddlebrown", "salmon", "sandybrown", "seagreen", "seashell",
        "sienna", "silver", "skyblue", "slateblue", "slategray", "slategrey", "snow",
        "springgreen", "steelblue", "tan", "teal", "thistle", "tomato", "turquoise", "violet",
        "wheat", "white", "whitesmoke", "yellow", "yellowgreen",
        "canvas", "canvastext", "linktext", "visitedtext", "activetext", "buttonface", "buttontext",
    ];

    /// <summary>
    /// The hand-authored stylesheets, discovered from the home page. The generated CSS
    /// isolation bundle is exempt: docs/agents/styling.md carves out the one surviving
    /// scoped file (#blazor-error-ui) as outside the layer model.
    /// </summary>
    private async Task<IReadOnlyList<SiteHarness.Stylesheet>> HandAuthoredStylesheetsAsync()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        var stylesheets = (await site.GetStylesheetsAsync("/"))
            .Where(s => !Regex.IsMatch(s.Href, @"WpblStats\.Web(\.[a-z0-9]+)?\.styles\.css$"))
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
