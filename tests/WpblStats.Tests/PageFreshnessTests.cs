using WpblStats.Web.Freshness;

namespace WpblStats.Tests;

/// <summary>
/// The rule itself, with no HTTP and no database — which is half the reason ADR-0007 put it
/// in an owned type rather than in the pages.
/// </summary>
public sealed class PageFreshnessTests
{
    private static readonly SettlementState NothingSettled = new(false, false);
    private static readonly SettlementState SubjectOnly = new(SubjectSettled: true, SeasonSettled: false);
    private static readonly SettlementState Everything = new(SubjectSettled: true, SeasonSettled: true);

    [Theory]
    [InlineData("/", PageSubjectKind.League, "")]
    [InlineData("/leaders/batting", PageSubjectKind.League, "")]
    [InlineData("/leaders/pitching", PageSubjectKind.League, "")]
    [InlineData("/quarantine", PageSubjectKind.League, "")]
    [InlineData("/players", PageSubjectKind.League, "")]
    [InlineData("/about", PageSubjectKind.Copy, "")]
    [InlineData("/games/qk2oug9ikob2a1hl", PageSubjectKind.Game, "qk2oug9ikob2a1hl")]
    [InlineData("/players/v3d0akr1chosb9hc", PageSubjectKind.Player, "v3d0akr1chosb9hc")]
    [InlineData("/teams/vhubhz8li07tmgq8", PageSubjectKind.Team, "vhubhz8li07tmgq8")]
    public void Of_RecognizesEveryPageThisSiteServes(string path, PageSubjectKind kind, string providerId)
    {
        var subject = PageSubject.Of(path);

        Assert.Equal(kind, subject.Kind);
        Assert.Equal(providerId, subject.ProviderId);
    }

    /// <summary>
    /// The router matches route segments case-insensitively, so this has to as well: a
    /// subject it fails to recognize gets no header, and <c>/Games/&lt;id&gt;</c> would
    /// then be the one box score with no declared freshness.
    /// </summary>
    [Theory]
    [InlineData("/About", PageSubjectKind.Copy)]
    [InlineData("/Leaders/Batting", PageSubjectKind.League)]
    [InlineData("/Games/qk2oug9ikob2a1hl", PageSubjectKind.Game)]
    public void Of_MatchesRouteSegmentsTheWayTheRouterDoes(string path, PageSubjectKind kind) =>
        Assert.Equal(kind, PageSubject.Of(path).Kind);

    /// <summary>
    /// A path with no page behind it declares nothing, so nothing caches it. The list is
    /// deliberately open at the bottom: a page added later and not taught to this is
    /// uncached rather than cached wrongly.
    /// </summary>
    [Theory]
    [InlineData("/sitemap.xml")]
    [InlineData("/health")]
    [InlineData("/not-found")]
    [InlineData("/Error")]
    [InlineData("/styleguide")]
    [InlineData("/leaders")]
    [InlineData("/leaders/fielding")]
    [InlineData("/games/qk2oug9ikob2a1hl/plays")]
    [InlineData("/css/site.css")]
    public void Of_HasNoSubjectForAPathWithNoPageBehindIt(string path)
    {
        Assert.Equal(PageSubjectKind.None, PageSubject.Of(path).Kind);
        Assert.Null(PageFreshness.Of(PageSubject.Of(path), Everything));
    }

    [Fact]
    public void Boxscore_IsLiveUntilItsGameIsSettled() =>
        Assert.Equal(FreshnessTier.Live, Tier("/games/g1", NothingSettled));

    [Fact]
    public void Boxscore_SettlesWithItsOwnGameWhileTheSeasonIsStillBeingPlayed() =>
        Assert.Equal(FreshnessTier.SettledThisSeason, Tier("/games/g1", SubjectOnly));

    [Fact]
    public void Boxscore_ReachesTheArchiveTierOnlyWhenItsWholeSeasonIsSettled() =>
        Assert.Equal(FreshnessTier.SettledSeasonOver, Tier("/games/g1", Everything));

    [Fact]
    public void TeamPage_SettlesWithItsOwnGames() =>
        Assert.Equal(FreshnessTier.SettledThisSeason, Tier("/teams/t1", SubjectOnly));

    /// <summary>
    /// The case route shape gets wrong, and 22% of human reads. Her page marks where she
    /// leads the league, so a season with a game left to play can still move it however
    /// finished her own team is.
    /// </summary>
    [Fact]
    public void PlayerPage_StaysLiveWhileTheLeagueDoes() =>
        Assert.Equal(FreshnessTier.Live, Tier("/players/p1", SubjectOnly));

    [Fact]
    public void PlayerPage_SettlesWhenTheSeasonDoes() =>
        Assert.Equal(FreshnessTier.SettledSeasonOver, Tier("/players/p1", Everything));

    [Theory]
    [InlineData("/")]
    [InlineData("/leaders/batting")]
    [InlineData("/quarantine")]
    public void LeaguePage_IsNeverSettledMidSeason(string path) =>
        Assert.Equal(FreshnessTier.Live, Tier(path, SubjectOnly));

    [Theory]
    [InlineData("/")]
    [InlineData("/leaders/batting")]
    [InlineData("/quarantine")]
    public void LeaguePage_SettlesWithTheLastGameOfTheSeason(string path) =>
        Assert.Equal(FreshnessTier.SettledSeasonOver, Tier(path, Everything));

    /// <summary>Copy does not consult the league at all.</summary>
    [Fact]
    public void Copy_IsTheSameTierWhateverTheLeagueIsDoing()
    {
        Assert.Equal(FreshnessTier.Copy, Tier("/about", NothingSettled));
        Assert.Equal(FreshnessTier.Copy, Tier("/about", Everything));
    }

    /// <summary>
    /// ADR-0007 point 2. The browser cache cannot be purged, so its window never scales
    /// with the tier — that is what keeps a revoked settlement (#87, #49) correctable.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryTier))]
    public void BrowserWindow_IsThirtySecondsOnEveryTier(FreshnessTier tier)
    {
        Assert.Equal(TimeSpan.FromSeconds(30), PageFreshness.BrowserTtl);
        Assert.Contains("max-age=30,", new PageFreshness(tier).CacheControl);
    }

    /// <summary>
    /// ADR-0007 point 7: the mechanism ships, the long TTLs do not. Widening a tier means
    /// editing this test as well, which is the point — the ADR's consequences section names
    /// what has to be true first.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryTier))]
    public void EdgeWindow_ShipsAtSixtySecondsUniform(FreshnessTier tier) =>
        Assert.Equal(TimeSpan.FromSeconds(60), new PageFreshness(tier).EdgeTtl);

    [Fact]
    public void CacheControl_NamesBothCachesAndAllowsTheSharedOne() =>
        Assert.Equal(
            "public, max-age=30, s-maxage=60",
            new PageFreshness(FreshnessTier.SettledSeasonOver).CacheControl);

    public static TheoryData<FreshnessTier> EveryTier() =>
        [.. Enum.GetValues<FreshnessTier>()];

    private static FreshnessTier Tier(string path, SettlementState state)
    {
        var freshness = PageFreshness.Of(PageSubject.Of(path), state);
        Assert.NotNull(freshness);
        return freshness.Value.Tier;
    }
}
