using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;
using WpblStats.Web.Freshness;

namespace WpblStats.Tests;

/// <summary>
/// The Cloudflare half of ADR-0007, asserted on the Terraform that configures it. The
/// site can only declare a freshness; whether anything honours it is decided in a rule
/// nothing in the test suite would otherwise see, and getting it wrong is silent — HTML
/// goes on reaching the edge as <c>dynamic</c> exactly as it did before the work (#48).
/// </summary>
public sealed class EdgeCachePolicyTests
{
    private static readonly string Cache =
        File.ReadAllText(Path.Combine(Repository.Root(), "terraform", "cache.tf"));

    /// <summary>
    /// The one rule's expression, which is what decides who the rule is about — read as
    /// Cloudflare will read it, with HCL's escaping taken back off.
    /// </summary>
    private static string Expression =>
        Regex.Match(Cache, @"expression\s*=\s*""(.*)""").Groups[1].Value.Replace("\\\"", "\"");

    [Fact]
    public void HtmlIsMadeEligibleForCache()
    {
        // The Free plan does not cache HTML whatever the origin says, so the Cache-Control
        // the site now emits is inert until a rule marks these responses eligible.
        Assert.Matches(@"phase\s*=\s*""http_request_cache_settings""", Cache);
        Assert.Matches(@"cache\s*=\s*true", Cache);
    }

    [Fact]
    public void TheEdgeAndTheBrowserAreToldToRespectTheOrigin_AndNothingElse()
    {
        // The whole design is that the page computed its own lifetime from domain state
        // the edge cannot see. An override anywhere here replaces that answer with a
        // number someone typed, and the tiers stop widening by themselves in September.
        Assert.Contains("mode = \"respect_origin\"", Cache);
        Assert.DoesNotContain("override_origin", Cache);
        Assert.DoesNotContain("bypass_by_default", Cache);
    }

    [Fact]
    public void StaleContentIsServedWhileTheOriginIsAsked()
    {
        // The five 522 bursts of 2026-08-06/07 were reader-visible only because there was
        // nothing cached to serve in the origin's place (ADR-0007).
        Assert.Contains("disable_stale_while_updating = false", Cache);
    }

    [Fact]
    public void TheHealthProbeIsNotCacheable()
    {
        // /health short-circuits the pipeline, so it carries no Cache-Control at all — and
        // a rule that makes it eligible anyway hands it to Cloudflare's default TTL. A
        // cached health check reports the state of a container that may have died since,
        // and it is 15% of origin requests (#99).
        Assert.Contains("/health", Expression);
        Assert.Contains("not starts_with(http.request.uri.path, \"/health\")", Expression);
    }

    /// <summary>
    /// The rule matches extensionless paths, which is what the site's pages are and what
    /// nothing else it serves is: the sitemap, the favicons, the framework files and the
    /// scoped stylesheet all carry one, and all keep the caching they already had.
    /// </summary>
    [Theory]
    [InlineData("/")]
    [InlineData("/about")]
    [InlineData("/quarantine")]
    [InlineData("/leaders/batting")]
    [InlineData("/leaders/pitching")]
    [InlineData("/games/qk2oug9ikob2a1hl")]
    [InlineData("/players/v3d0akr1chosb9hc")]
    [InlineData("/teams/vhubhz8li07tmgq8")]
    public void EveryPathThatDeclaresAFreshnessIsOneTheRuleMatches(string path)
    {
        Assert.Contains("http.request.uri.path.extension eq \"\"", Expression);
        Assert.NotEqual(PageSubjectKind.None, PageSubject.Of(path).Kind);
        Assert.Equal("", Path.GetExtension(path));
    }

    [Fact]
    public void OneRuleIsSpent_NotSeveral()
    {
        // Ten Cache Rules per zone on the Free plan, checked 2026-08-13. The state-driven
        // design exists partly so this stays at one however many routes the site grows.
        Assert.Single(Regex.Matches(Cache, @"^\s+action\s*=", RegexOptions.Multiline));
    }
}
