using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using WpblStats.Data;

namespace WpblStats.Tests;

/// <summary>
/// The switch that says a game has become quarantined. Unlike the four dead-man's
/// switches, this one only ever has something to say — so what matters is that it says it
/// to the right URL, says which game, goes green again when the condition clears, and
/// never makes noise on a machine nobody is watching.
/// </summary>
public sealed class QuarantineSwitchTests
{
    private const string Url = "https://hc-ping.test/abc123";
    private const string GameId = "qk2oug9ikob2a1hl";

    [Fact]
    public async Task AFinding_PingsFailAndNamesTheGameAndItsCause()
    {
        var pings = new RecordingHandler();
        await Switch(pings, Url).ReportAsync([new QuarantinedGame(GameId, "The cause has not been established.")]);

        var ping = Assert.Single(pings.Requests);
        Assert.Equal($"{Url}/fail", ping.Url);

        // Named, because the point of the alert is to say which game: an email that only
        // says "something is quarantined" sends whoever reads it back to the site to find
        // out what, which is the trip the alert exists to save.
        Assert.Contains(GameId, ping.Body);
        Assert.Contains("The cause has not been established.", ping.Body);
        Assert.Contains($"https://wpblstats.com/games/{GameId}", ping.Body);
    }

    [Fact]
    public async Task NothingQuarantined_PingsSuccessSoTheSwitchGoesGreen()
    {
        var pings = new RecordingHandler();
        await Switch(pings, Url).ReportAsync([]);

        var ping = Assert.Single(pings.Requests);
        Assert.Equal(Url, ping.Url);

        // Not "no quarantined games": this switch is green over a game that disagrees for
        // a defect in the league's own play-by-play (#171), which /quarantine still lists.
        Assert.Contains("No game disagrees for a reason that may be this site's.", ping.Body);
    }

    [Fact]
    public async Task EveryQuarantinedGameIsNamed_NotJustTheOneThatChanged()
    {
        var pings = new RecordingHandler();
        await Switch(pings, Url).ReportAsync([
            new QuarantinedGame("aaaa", "First cause."),
            new QuarantinedGame("bbbb", "Second cause."),
        ]);

        // The switch carries a condition rather than an event: with two games quarantined
        // and one lifting, it must stay red and say so about the one still holding lines
        // back. So every report states the whole current state.
        var ping = Assert.Single(pings.Requests);
        Assert.Contains("aaaa", ping.Body);
        Assert.Contains("bbbb", ping.Body);
    }

    [Fact]
    public async Task ASecondGameArrivingWhileAlreadyRed_ReArmsTheSwitchSoItNotifiesAgain()
    {
        var pings = new RecordingHandler();
        var quarantineSwitch = Switch(pings, Url);

        await quarantineSwitch.ReportAsync([new QuarantinedGame("aaaa", "First.")]);
        await quarantineSwitch.ReportAsync([new QuarantinedGame("aaaa", "First."), new QuarantinedGame("bbbb", "Second.")]);

        // healthchecks.io notifies on a change of status, not on a ping, so a second /fail
        // while already down would mail nobody — the first quarantined game would silence
        // every one after it. Green then red again is what makes the second game as loud
        // as the first.
        Assert.Equal([$"{Url}/fail", Url, $"{Url}/fail"], pings.Requests.Select(r => r.Url));

        // And the green one explains itself, because it arrives as an "is UP" email
        // seconds before the "is DOWN" that follows it.
        Assert.Contains("Nothing has been resolved.", pings.Requests[1].Body);
        Assert.Contains("bbbb", pings.Requests[2].Body);
    }

    [Fact]
    public async Task ASetThatOnlyShrinks_DoesNotReArm()
    {
        var pings = new RecordingHandler();
        var quarantineSwitch = Switch(pings, Url);

        await quarantineSwitch.ReportAsync([new QuarantinedGame("aaaa", "First."), new QuarantinedGame("bbbb", "Second.")]);
        await quarantineSwitch.ReportAsync([new QuarantinedGame("bbbb", "Second.")]);

        // Still red, nothing new to say: one game reconciling while another still holds
        // lines back is not worth waking anyone, and a re-arm would mail twice to say so.
        Assert.Equal([$"{Url}/fail", $"{Url}/fail"], pings.Requests.Select(r => r.Url));
    }

    [Fact]
    public async Task TheFirstReportOfAProcess_NeverReArms()
    {
        var pings = new RecordingHandler();

        // The startup sync, on a box where two games are already quarantined. A re-arm here
        // would mail on every deploy about games nobody has learned anything new about.
        await Switch(pings, Url).ReportAsync([
            new QuarantinedGame("aaaa", "First."),
            new QuarantinedGame("bbbb", "Second."),
        ]);

        Assert.Equal($"{Url}/fail", Assert.Single(pings.Requests).Url);
    }

    [Fact]
    public async Task AReportThatDidNotLand_IsNotRememberedAsHavingBeenSaid()
    {
        var pings = new RecordingHandler { Status = HttpStatusCode.InternalServerError };
        var quarantineSwitch = Switch(pings, Url);

        await quarantineSwitch.ReportAsync([new QuarantinedGame("aaaa", "First.")]);
        pings.Status = HttpStatusCode.OK;
        await quarantineSwitch.ReportAsync([new QuarantinedGame("aaaa", "First."), new QuarantinedGame("bbbb", "Second.")]);

        // Nobody was ever told about aaaa, so bbbb arriving is still the switch's first
        // successful word on the subject: a plain /fail turns a check that is still green
        // red, and re-arming would mail an "is UP" about a site nobody had heard from.
        // What must not happen is bbbb being swallowed because a failed ping counted.
        Assert.Equal([$"{Url}/fail", $"{Url}/fail"], pings.Requests.Select(r => r.Url));
        Assert.Contains("bbbb", pings.Requests[1].Body);

        // Now that one has landed, a third game does re-arm.
        await quarantineSwitch.ReportAsync([
            new QuarantinedGame("aaaa", "First."),
            new QuarantinedGame("bbbb", "Second."),
            new QuarantinedGame("cccc", "Third."),
        ]);
        Assert.Equal(Url, pings.Requests[2].Url);
    }

    [Fact]
    public async Task AReportSaysWhetherItLanded()
    {
        var landed = new RecordingHandler();
        Assert.True(await Switch(landed, Url).ReportAsync([]));

        var refused = new RecordingHandler { Status = HttpStatusCode.NotFound };
        Assert.False(await Switch(refused, Url).ReportAsync([]));

        // True with no switch to reach, so the startup sync's retry does not spin for ever
        // against a box that deliberately has no monitoring.
        var unconfigured = new RecordingHandler();
        Assert.True(await Switch(unconfigured, url: null).ReportAsync([]));
    }

    [Fact]
    public async Task ATrailingSlashOnTheConfiguredUrl_DoesNotDoubleUpOnFail()
    {
        var pings = new RecordingHandler();
        await Switch(pings, Url + "/").ReportAsync([new QuarantinedGame(GameId, "Cause.")]);

        Assert.Equal($"{Url}/fail", Assert.Single(pings.Requests).Url);
    }

    [Fact]
    public async Task NoUrlConfigured_PingsNothing()
    {
        // A local run and every test has nobody watching it, and must reach no network.
        var pings = new RecordingHandler();
        await Switch(pings, url: null).ReportAsync([new QuarantinedGame(GameId, "Cause.")]);

        Assert.Empty(pings.Requests);
    }

    [Fact]
    public async Task APingThatDoesNotLand_IsSwallowed()
    {
        // A missed ping is a false alarm; an ingest that threw over one is a lost
        // snapshot. Monitoring never interrupts the work it watches.
        var pings = new RecordingHandler { Status = HttpStatusCode.InternalServerError };
        await Switch(pings, Url).ReportAsync([new QuarantinedGame(GameId, "Cause.")]);

        var failing = new RecordingHandler { Throw = new HttpRequestException("no route to host") };
        await Switch(failing, Url).ReportAsync([new QuarantinedGame(GameId, "Cause.")]);
    }

    private static QuarantineSwitch Switch(RecordingHandler handler, string? url) =>
        new(new HttpClient(handler),
            new ConfigurationBuilder()
                .AddInMemoryCollection(url is null
                    ? []
                    : new Dictionary<string, string?> { ["Monitoring:QuarantineSwitchUrl"] = url })
                .Build(),
            NullLogger<QuarantineSwitch>.Instance);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public Exception? Throw { get; init; }
        public List<(string Url, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!.ToString(),
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));

            return Throw is not null ? throw Throw : new HttpResponseMessage(Status);
        }
    }
}
