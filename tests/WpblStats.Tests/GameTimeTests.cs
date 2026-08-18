using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// Every game time the site renders is a machine-readable instant with a UTC label inside
/// it, so the page is right with no script and the script we ship can localise it
/// (issue #63).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class GameTimeTests(PostgresFixture postgres)
{
    private const string Snapshot = "games-index-20260803T004813Z.json";

    // One game from that snapshot, and the two renderings of its start. The snapshot says
    // 21:00Z; the site says 22:00Z, because that entry carries the provider's Eastern
    // default over a Central venue and ingest re-stamps it (issue #73, ScheduledStartTests).
    private const string GameId = "8alsgvzc90ypwphl";
    private const string HomeTeamId = "fttth861nft1j2s7";
    private const string MachineReadable = "2026-08-01T22:00:00Z";
    private const string UtcLabel = "2026-08-01 10:00 PM UTC";

    /// <summary>The instant and its fallback label, as the component renders them together.</summary>
    private const string TimeElement = $"<time datetime=\"{MachineReadable}\">{UtcLabel}</time>";

    [Fact]
    public async Task ScheduleRow_CarriesTheInstant_AndReadsAsUtcWithoutScript()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(Snapshot);

        var row = HtmlAssert.TableRow(await site.GetHomePageAsync(), "data-game-id", GameId);

        Assert.Contains(TimeElement, row);
    }

    [Fact]
    public async Task EveryGameTimeOnTheSite_IsATimeElement()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(Snapshot);

        foreach (var path in new[] { "/", $"/teams/{HomeTeamId}", $"/games/{GameId}" })
        {
            var html = await site.GetPageAsync(path);

            Assert.Contains(TimeElement, html);

            // Nothing the visitor reads is a bare label the script would leave in UTC: as
            // many labels on the page as there are time elements around them. The head is
            // exempt — the box score's meta description is plain text with nowhere to put
            // an instant, and no script rewrites it.
            var body = html[html.IndexOf("<body", StringComparison.Ordinal)..];
            Assert.Equal(
                Regex.Matches(body, Regex.Escape(TimeElement)).Count,
                Regex.Matches(body, Regex.Escape(UtcLabel)).Count);
        }
    }

    [Fact]
    public async Task StartTheProviderHasNotSet_RendersTbdWithNoInstant()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        // /styleguide renders both states side by side, which is the only place a start
        // the feed has left unset appears without one being invented in the database.
        var section = await GameTimeSectionAsync(site);

        Assert.Contains("TBD", section);
        Assert.Single(Regex.Matches(section, "<time"));
    }

    [Fact]
    public async Task LocalTimeScript_ShipsDeferred_OnEveryPage()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(Snapshot);

        // Every page, because the tag is in the shell rather than on any one page.
        foreach (var path in new[] { "/", $"/teams/{HomeTeamId}", $"/games/{GameId}", "/styleguide" })
        {
            var html = await site.GetPageAsync(path);

            Assert.Matches("""<script defer src="[^"]*js/localtime[^"]*\.js"></script>""", html);
        }
    }

    private static async Task<string> GameTimeSectionAsync(SiteHarness site)
    {
        var html = await site.GetPageAsync("/styleguide");
        var match = Regex.Match(
            html, "<section[^>]*data-styleguide-game-time.*?</section>", RegexOptions.Singleline);
        Assert.True(match.Success, "/styleguide renders no game-time section");
        return match.Value;
    }
}
