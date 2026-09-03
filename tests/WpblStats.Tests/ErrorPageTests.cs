using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// What a reader sees when a page fails to render. <c>Program.cs</c> wires
/// <c>UseExceptionHandler("/Error")</c> for every environment that is not Development, so
/// this page is a production surface and not a developer's, which is the whole of #181:
/// the template it shipped as told the reader to set <c>ASPNETCORE_ENVIRONMENT</c>.
///
/// The rendering tests below ask for <c>/Error</c> by its route rather than by provoking a
/// failure, because the handler that would route a reader here is the one thing the test
/// host does not have: it runs as Development (see <c>AssetPolicyTests</c>), where that
/// branch is skipped. <see cref="ProductionWiresTheExceptionHandlerToThisPage"/> is what
/// ties the two halves together, and without it renaming the route would leave every
/// assertion here passing about a page nobody reaches.
///
/// One thing this page still cannot do is render during a database outage, which is the
/// failure it most exists for: the output cache sits behind the exception handler and its
/// key is a database read. That is #182, not this.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ErrorPageTests(PostgresFixture postgres)
{
    /// <summary>
    /// The template's "Development Mode" block was advice from its authors to whoever runs
    /// the app, rendered instead to the one reader who arrived while it was broken. Matched
    /// on the environment knob rather than on the paragraph, because the paragraph could be
    /// reworded and still be the same mistake.
    /// </summary>
    [Fact]
    public async Task TheErrorPage_SaysNothingAboutTheEnvironmentTheAppRunsIn()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var html = await site.GetPageAsync("/Error");

        Assert.DoesNotContain("ASPNETCORE_ENVIRONMENT", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Development", html, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// And it is a page of this site: the layout around it, a top-level heading for
    /// <c>FocusOnNavigate</c> to land on, and a link out, so the failure is not also a dead
    /// end.
    /// </summary>
    [Fact]
    public async Task TheErrorPage_IsLaidOutLikeTheSite_AndOffersAWayBack()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var html = await site.GetPageAsync("/Error");

        Assert.Contains("data-error", html);
        Assert.Contains("data-disclaimer", html);
        Assert.Contains("<h1", html);
        Assert.Contains("href=\"/\"", html);
    }

    /// <summary>
    /// Same rule as the 404: the body is re-executed at whichever URL failed, so a
    /// canonical here would name that URL as the preferred version of something. The
    /// <c>noindex</c> is the belt to the 500 status.
    /// </summary>
    [Fact]
    public async Task TheErrorPage_IsNoindexAndClaimsNoCanonical()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        var html = await site.GetPageAsync("/Error");

        Assert.Matches(new Regex("""<meta name="robots" content="noindex"\s*/?>"""), html);
        Assert.DoesNotContain("rel=\"canonical\"", html);
    }

    /// <summary>
    /// The half the test host cannot exercise: that this page is where a failed request is
    /// sent. Read off the source, which is the only place the coupling exists.
    /// </summary>
    [Fact]
    public void ProductionWiresTheExceptionHandlerToThisPage()
    {
        var program = File.ReadAllText(
            Path.Combine(Repository.Root(), "src", "WpblStats.Web", "Program.cs"));

        Assert.Contains("UseExceptionHandler(\"/Error\"", program, StringComparison.Ordinal);
    }
}
