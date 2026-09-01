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
    private static readonly string CacheTf =
        File.ReadAllText(Path.Combine(Repository.Root(), "terraform", "cache.tf"));

    /// <summary>The rule about the site's pages: everything with a freshness to respect.</summary>
    private const string PagesRule = "pages_declare_their_own_freshness";

    /// <summary>
    /// The rule about everything else the origin is asked for — the assets, and the
    /// WordPress files a .NET site has never had (#99).
    /// </summary>
    private const string NonPagesRule = "non_page_paths_absorb_their_404s";

    /// <summary>
    /// Each rule's own body, keyed by its <c>ref</c>. Split apart because the two rules
    /// deliberately answer differently — a 404 under one of them is a mistyped player id
    /// and under the other it is a scanner — so a whole-file assertion would pass while
    /// the wrong rule carried the number.
    /// </summary>
    private static readonly IReadOnlyList<(string Ref, string Body)> Rules = ParseRules();

    private static IReadOnlyList<(string Ref, string Body)> ParseRules()
    {
        var starts = Regex.Matches(CacheTf, @"^\s+ref\s*=\s*""(\w+)""", RegexOptions.Multiline);
        return [.. starts.Select((rule, index) => (
            Ref: rule.Groups[1].Value,
            Body: CacheTf[rule.Index..(index + 1 < starts.Count
                ? starts[index + 1].Index
                : CacheTf.Length)]))];
    }

    private static string Body(string rule) => Rules.Single(r => r.Ref == rule).Body;

    /// <summary>
    /// A rule's expression, which is what decides who it is about — read as Cloudflare will
    /// read it, with HCL's escaping taken back off.
    /// </summary>
    private static string Expression(string rule) =>
        Regex.Match(Body(rule), @"expression\s*=\s*""(.*)""").Groups[1].Value.Replace("\\\"", "\"");

    /// <summary>
    /// What a rule tells the edge to do with a response of this status: seconds, or -1 for
    /// no-store. Singles and ranges are read together, because which of the two a status is
    /// expressed by is a detail of the file and not of the policy.
    /// </summary>
    private static int? EdgeTtlFor(string rule, int status)
    {
        var body = Body(rule);
        foreach (Match entry in Regex.Matches(
            body, @"status_code\s*=\s*(\d+)\s*value\s*=\s*(-?\d+)"))
        {
            if (int.Parse(entry.Groups[1].Value) == status)
                return int.Parse(entry.Groups[2].Value);
        }

        foreach (Match entry in Regex.Matches(
            body, @"status_code_range\s*=\s*\{\s*from\s*=\s*(\d+)\s*to\s*=\s*(\d+)\s*\}\s*value\s*=\s*(-?\d+)"))
        {
            if (status >= int.Parse(entry.Groups[1].Value) && status <= int.Parse(entry.Groups[2].Value))
                return int.Parse(entry.Groups[3].Value);
        }

        return null;
    }

    [Fact]
    public void HtmlIsMadeEligibleForCache()
    {
        // The Free plan does not cache HTML whatever the origin says, so the Cache-Control
        // the site now emits is inert until a rule marks these responses eligible.
        Assert.Matches(@"phase\s*=\s*""http_request_cache_settings""", CacheTf);
        Assert.Matches(@"cache\s*=\s*true", CacheTf);
    }

    [Fact]
    public void TheEdgeAndTheBrowserAreToldToRespectTheOrigin_AndNothingElse()
    {
        // The whole design is that the page computed its own lifetime from domain state
        // the edge cannot see. An override anywhere here replaces that answer with a
        // number someone typed, and the tiers stop widening by themselves in September.
        // Twice per rule: the edge cache and the browser's, both deferring to the response.
        foreach (var rule in Rules)
            Assert.Equal(2, Regex.Matches(rule.Body, @"mode\s*=\s*""respect_origin""").Count);
        Assert.DoesNotContain("override_origin", CacheTf);
        Assert.DoesNotContain("bypass_by_default", CacheTf);
    }

    [Fact]
    public void StaleContentIsServedWhileTheOriginIsAsked()
    {
        // The five 522 bursts of 2026-08-06/07 were reader-visible only because there was
        // nothing cached to serve in the origin's place (ADR-0007).
        Assert.Contains("disable_stale_while_updating = false", CacheTf);
    }

    [Fact]
    public void TheHealthProbeIsNotCacheable()
    {
        // /health short-circuits the pipeline, so it carries no Cache-Control at all — and
        // a rule that makes it eligible anyway hands it to Cloudflare's default TTL. A
        // cached health check reports the state of a container that may have died since,
        // and it is 15% of origin requests (#99).
        // Lowercased, because the origin answers /Health with the same headerless `ok`:
        // the predicate has to exclude what the route matches, not how it was typed.
        Assert.Contains(
            "not starts_with(lower(http.request.uri.path), \"/health\")", Expression(PagesRule));

        // And the other rule cannot reach it either: the probe carries no extension, which
        // is that rule's whole predicate.
        Assert.Contains("http.request.uri.path.extension ne \"\"", Expression(NonPagesRule));
        Assert.Equal("", Path.GetExtension("/health"));
    }

    /// <summary>
    /// The three files the origin serves with no <c>Cache-Control</c> of their own, and the
    /// only 200s the non-page rule would otherwise hand to Cloudflare's default TTL — the
    /// same trap /health is carved out of. Their extensions are also exactly the ones the
    /// scanner sweep asks for, so this cannot be done by extension.
    /// </summary>
    [Fact]
    public void TheTextFilesTheOriginServesHeaderlessAreCarvedOut()
    {
        Assert.Contains(
            "not (lower(http.request.uri.path) in {\"/sitemap.xml\" \"/robots.txt\" \"/llms.txt\"})",
            Expression(NonPagesRule));
    }

    [Fact]
    public void ThePagesRuleIsAboutExtensionlessPaths()
    {
        // Which is what the site's pages are and what nothing else it serves is: the
        // sitemap, the favicons, the framework files and the scoped stylesheet all carry
        // an extension, and all keep the caching they already had. Cloudflare's `matches`
        // would say this more directly and is Business-and-above.
        Assert.Contains("http.request.uri.path.extension eq \"\"", Expression(PagesRule));
    }

    /// <summary>
    /// Every page the site declares a freshness for is one that rule reaches. The
    /// extension is read with .NET's answer rather than Cloudflare's, which is an
    /// approximation — close enough to catch a page route that grows a dot in it, which is
    /// the way this would actually break.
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
        Assert.NotEqual(PageSubjectKind.None, PageSubject.Of(path).Kind);
        Assert.Equal("", Path.GetExtension(path));
    }

    /// <summary>
    /// The paths the scanner sweep actually asks for are ones the pages rule cannot see:
    /// they carry an extension a .NET site has no page behind, which is why #99 needed a
    /// rule of its own rather than a wider number in the one that existed.
    /// </summary>
    [Theory]
    [InlineData("/wp-admin/install.php")]
    [InlineData("/wp-includes/wlwmanifest.xml")]
    [InlineData("/xmlrpc.php")]
    public void TheFloodedPathsAreOnesOnlyTheNonPageRuleReaches(string path)
    {
        Assert.NotEqual("", Path.GetExtension(path));
        Assert.Equal(PageSubjectKind.None, PageSubject.Of(path).Kind);
    }

    /// <summary>
    /// The point of #99: one IP asked for <c>/wp-admin/install.php</c> 732 times in eight
    /// days and 469 of those were a full Blazor render at the origin. Nothing on these
    /// paths ever becomes a page — every route the site serves is extensionless — so the
    /// 404 is permanent and the edge can hold it long enough to absorb a sweep.
    /// </summary>
    [Fact]
    public void AScannerSweepIsAbsorbedAtTheEdgeRatherThanRenderedAtTheOrigin()
    {
        Assert.Equal(3600, EdgeTtlFor(NonPagesRule, 404));
    }

    /// <summary>
    /// A page's 404 is a different animal: a mistyped id is a scanner's, but an id the
    /// ingest has not reached yet is a real page half a poll early, and a cached 404 would
    /// answer that URL after it existed. So it gets the same minute everything else on the
    /// site is allowed, and no more (ADR-0007 point 7).
    /// </summary>
    [Fact]
    public void AMissingPageIsHeldNoLongerThanAPageThatIsThere()
    {
        var homePage = PageFreshness.Of(new PageSubject(PageSubjectKind.League), default)!.Value;

        Assert.Equal(60, EdgeTtlFor(PagesRule, 404));
        Assert.Equal((int)homePage.EdgeTtl.TotalSeconds, EdgeTtlFor(PagesRule, 404));
    }

    /// <summary>
    /// Only the 404 was widened. Everything else that is not a page with a lifetime stays
    /// pinned to no-store — including the 301 a superseded box score answers with, which
    /// ADR-0006 and #87 both say is revocable.
    /// </summary>
    [Theory]
    [InlineData(PagesRule, 301)]
    [InlineData(PagesRule, 403)]
    [InlineData(PagesRule, 429)]
    [InlineData(PagesRule, 500)]
    [InlineData(PagesRule, 522)]
    [InlineData(NonPagesRule, 301)]
    [InlineData(NonPagesRule, 403)]
    [InlineData(NonPagesRule, 429)]
    [InlineData(NonPagesRule, 500)]
    [InlineData(NonPagesRule, 522)]
    public void EverythingOtherThanTheNotFoundIsStillNoStore(string rule, int status) =>
        Assert.Equal(-1, EdgeTtlFor(rule, status));

    [Fact]
    public void TwoRulesAreSpent_OfTen()
    {
        // Ten Cache Rules per zone on the Free plan, checked 2026-08-13. The state-driven
        // design exists partly so this does not grow with the site's routes: the second
        // rule is not another route tier, it is everything that is not a route at all.
        Assert.Equal(2, Regex.Matches(CacheTf, @"^\s+action\s*=", RegexOptions.Multiline).Count);
        Assert.Equal([PagesRule, NonPagesRule], Rules.Select(rule => rule.Ref));
    }
}
