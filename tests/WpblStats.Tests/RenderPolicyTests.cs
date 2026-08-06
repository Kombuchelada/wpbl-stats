using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The site is static server-side rendering with neither streaming nor interactivity, and
/// every page's load guard depends on that (issue #67).
///
/// Blazor renders a component once at the first await inside <c>OnInitializedAsync</c> that
/// actually yields, and which await that is is not fixed — it moves with connection-pool
/// warmth. Every page here therefore has an intermediate render in which the fields loaded
/// after that await are still empty. What makes those renders harmless is that a
/// non-streaming response is not written until the component tree is quiescent: the
/// intermediate markup is discarded, so neither the browser nor the output cache can hold a
/// half-rendered page. The evidence is <c>PlayerPage</c>'s intermittent CI 500 (runs
/// 31044164183 and 31018966180) — a status code the request could only still be choosing
/// because nothing had been flushed yet.
///
/// Turn either knob and that stops being true, and every page has to be gated on a flag set
/// as the last statement of <c>OnInitializedAsync</c> — the shape <c>PlayerPage</c> already
/// uses — first. Guarding on the first field loaded, which is what the rest of the pages do,
/// would then ship a page announcing no quarantined games or an empty standings table. That
/// is not hypothetical: enabling streaming on <c>Quarantine.razor</c> puts "No quarantined
/// games — every final game reconciles." into the body of a page listing one.
/// </summary>
public sealed class RenderPolicyTests
{
    [Fact]
    public void NoComponent_OptsIntoStreamingRendering()
    {
        // Over the .cs files as well as the .razor ones: the attribute is just as effective
        // on a code-behind, and the day someone adds one is the day this would stop looking.
        foreach (var (path, source) in WebSources("*.razor", "*.cs"))
            Assert.False(source.Contains("StreamRendering", StringComparison.Ordinal),
                $"{path} opts into streaming rendering — gate every page on a load flag first.");
    }

    [Fact]
    public void NoComponent_OptsIntoAnInteractiveRenderMode()
    {
        // `@rendermode` is the per-component opt-in and the AddInteractive* calls are the
        // app-wide one. Neither does anything without the other, so both are checked. The
        // directive is lower-case by definition, and matching it case-sensitively is what
        // keeps a component named RenderModeSomething from reading as an opt-in.
        foreach (var (path, source) in WebSources("*.razor"))
            Assert.False(source.Contains("@rendermode", StringComparison.Ordinal),
                $"{path} opts into an interactive render mode — gate every page on a load flag first.");

        var program = File.ReadAllText(Path.Combine(WebRoot, "Program.cs"));
        Assert.DoesNotContain("AddInteractive", program, StringComparison.Ordinal);
    }

    private static IEnumerable<(string Path, string Source)> WebSources(params string[] patterns) =>
        patterns
            .SelectMany(pattern => Directory.EnumerateFiles(WebRoot, pattern, SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(path => (Path.GetRelativePath(WebRoot, path), File.ReadAllText(path)));

    private static string WebRoot { get; } =
        Path.Combine(Repository.Root(), "src", "WpblStats.Web");
}
