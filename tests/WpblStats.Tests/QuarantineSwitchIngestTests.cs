using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WpblStats.Data;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// What the ingestor tells the switch. The transition it already logs is the trigger
/// (issue #103), so the tests here are about *when* it reports — which is the whole
/// difference between an alert somebody reads and one they filter.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class QuarantineSwitchIngestTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string GameId = "qk2oug9ikob2a1hl";
    private const string FinalBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string CorruptedBoxscore = "boxscore-corrupted-gianelloni-hits.json";

    [Fact]
    public async Task StartingUp_StatesWhatIsQuarantinedNow()
    {
        var reports = new RecordingSwitch();
        await using var site = await SiteHarness.StartAsync(postgres, Register(reports));

        // A process that came up to a condition it never saw arrive still reports it, and
        // the startup drain is deliberately silent otherwise — a rebuilt droplet replays
        // the whole Archive, and every game that ever failed to reconcile would transition
        // in and back out as its snapshots went by. This says the same thing in one ping.
        Assert.Empty(await reports.NextAsync());
    }

    [Fact]
    public async Task AGameBecomingQuarantined_IsReportedNamingIt()
    {
        var (site, reports) = await StartedAsync();
        await using var _ = site;
        await site.IngestGamesIndexAsync(GamesSnapshot);

        await site.IngestBoxscoreAsync(CorruptedBoxscore);

        var game = Assert.Single(Assert.Single(reports.Reports));
        Assert.Equal(GameId, game.ProviderId);

        // The cause travels with it, so the notification answers "what happened" without a
        // trip to the site — the same prose /quarantine renders.
        Assert.Contains("has not been established", game.Cause);
    }

    [Fact]
    public async Task TheSameQuarantine_IsNotReportedAgainOnEveryLaterSnapshot()
    {
        var (site, reports) = await StartedAsync();
        await using var _ = site;
        await site.IngestGamesIndexAsync(GamesSnapshot);

        // The reconciliation watch re-ingests a final game hourly for as many days as the
        // window is long. Reporting the state rather than the transition would mail a few
        // hundred times about one game, which is how an alert gets filtered.
        await site.IngestBoxscoreAsync(CorruptedBoxscore, snapshotKey: "rest/boxscore/x/1.json");
        await site.IngestBoxscoreAsync(CorruptedBoxscore, snapshotKey: "rest/boxscore/x/2.json");
        await site.IngestBoxscoreAsync(CorruptedBoxscore, snapshotKey: "rest/boxscore/x/3.json");

        Assert.Single(reports.Reports);
    }

    [Fact]
    public async Task ACorrectedSnapshot_ReportsTheAllClear()
    {
        var (site, reports) = await StartedAsync();
        await using var _ = site;
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(CorruptedBoxscore);

        await site.IngestBoxscoreAsync(FinalBoxscore);

        // The switch has to be told the condition cleared, or it stays red over a game
        // that reconciled itself hours later — the common case, and the one the nightly
        // sweep is deliberately too slow to catch.
        Assert.Equal(2, reports.Reports.Count);
        Assert.Empty(reports.Reports[1]);
    }

    [Fact]
    public async Task AGameThatNeverQuarantines_ReportsNothingAtAll()
    {
        var (site, reports) = await StartedAsync();
        await using var _ = site;
        await site.IngestGamesIndexAsync(GamesSnapshot);

        await site.IngestBoxscoreAsync(FinalBoxscore);

        Assert.Empty(reports.Reports);
    }

    [Fact]
    public async Task ASwitchThatThrows_DoesNotCostTheSnapshot()
    {
        var (site, _) = await StartedAsync(new RecordingSwitch { Throw = new InvalidOperationException("on fire") });
        await using var _site = site;
        await site.IngestGamesIndexAsync(GamesSnapshot);

        await site.IngestBoxscoreAsync(CorruptedBoxscore);

        // The rows are committed before the switch is told, so a failure there leaves the
        // ingest done rather than replaying a snapshot that succeeded.
        Assert.Contains("data-quarantined-game-id", await site.GetPageAsync("/quarantine"));
    }

    /// <summary>
    /// What the switch reports is narrower than what disagrees, and the line is the
    /// attribution (#171). Before ADR-0011 every disagreement held stat lines back, so
    /// every disagreement was worth an email and an investigation. Now a defect in the
    /// league's own play-by-play costs nothing a reader can see — the lines it names
    /// publish the league's figures and <c>/quarantine</c> says why — and there is nothing
    /// a session on Homelab could find out or a commit here could fix. What is still worth
    /// waking somebody for is a disagreement that may be this site's: attributed to this
    /// site's reading, or attributed to nobody, which is where the answer is not yet known
    /// and finding it is exactly the investigation's job.
    /// </summary>
    [Theory]
    [InlineData("play 41 has no description and no batter", false)]
    [InlineData("the league published a corrupted clause in play 63", false)]
    [InlineData("Alyssa Coria matches no rostered player for either team", true)]
    [InlineData("Marisol Vance: derived 9 at-bats, boxscore 6", true)]
    public async Task OnlyADisagreementThatMayBeThisSites_ReachesTheSwitch(string reason, bool reported)
    {
        var (site, _) = await StartedAsync();
        await using var _site = site;
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);
        await site.ExecuteAsync(async db =>
            (await db.Games.SingleAsync(g => g.ProviderId == GameId)).QuarantineReasons = [reason]);

        var current = await site.QueryAsync(db => QuarantineState.CurrentAsync(db));

        Assert.Equal(reported, current.Any(g => g.ProviderId == GameId));
    }

    /// <summary>
    /// A site past its startup sync, with that sync's report discarded — so a test that is
    /// about an ingest counts only the reports its own ingests caused. Waited for rather
    /// than assumed: the ingest job catches up on its own clock, and a sync landing
    /// mid-test would otherwise show up as an extra report at an unpredictable moment.
    /// </summary>
    private async Task<(SiteHarness Site, RecordingSwitch Reports)> StartedAsync(RecordingSwitch? reports = null)
    {
        reports ??= new RecordingSwitch();
        var site = await SiteHarness.StartAsync(postgres, Register(reports));
        await reports.NextAsync();
        reports.Reports.Clear();
        return (site, reports);
    }

    private static Action<IServiceCollection> Register(IQuarantineSwitch quarantineSwitch) =>
        services => services.Replace(ServiceDescriptor.Singleton(quarantineSwitch));

    private sealed class RecordingSwitch : IQuarantineSwitch
    {
        private readonly TaskCompletionSource _reported = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Exception? Throw { get; init; }
        public List<IReadOnlyList<QuarantinedGame>> Reports { get; } = [];

        public Task<bool> ReportAsync(IReadOnlyList<QuarantinedGame> quarantined, CancellationToken cancellationToken = default)
        {
            Reports.Add(quarantined);
            _reported.TrySetResult();
            return Throw is not null ? throw Throw : Task.FromResult(true);
        }

        /// <summary>Waits for the first report, and returns it.</summary>
        public async Task<IReadOnlyList<QuarantinedGame>> NextAsync()
        {
            await _reported.Task.WaitAsync(TimeSpan.FromSeconds(30));
            return Reports[0];
        }
    }
}
