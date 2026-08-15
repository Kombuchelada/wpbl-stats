using System.Diagnostics;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// <c>scripts/quarantine-stall-alert.sh</c> — the <c>Notification</c> hook that
/// <c>deploy/claude/quarantine-investigation.settings.json</c> wires into the unattended
/// investigation session (issue #133).
///
/// <para>
/// The failure it exists to close is the quietest one this project has: a session that hits
/// a permission prompt with nobody at the keyboard looks exactly like a session thinking —
/// tmux alive, transcript stopped, no notification ever sent — so the whole feature can be
/// dead while everything watching it stays green. Every test below is a way that alert
/// could fail to arrive.
/// </para>
///
/// <para>
/// The script is run for real against <see cref="FakeHealthchecks"/>, which serves both the
/// management API it creates its check through and the ping URL it then raises.
/// </para>
/// </summary>
public sealed class QuarantineStallAlertTests : IAsyncLifetime
{
    /// <summary>
    /// What Claude Code 2.1.233 actually sends, captured from a session left sitting at a
    /// permission prompt on 2026-08-15. Note <c>message</c>: the hooks reference documents
    /// the same field as <c>notification_message</c>, and a reader that believed the
    /// documentation would have sent an alert with nothing in it.
    /// </summary>
    private const string PermissionPrompt = """
        {
          "session_id": "0bbd03a6-d68b-4ebd-b64b-d9bd7b15ba92",
          "transcript_path": "~/.claude/projects/-home-user-wpbl-stats/0bbd03a6.jsonl",
          "cwd": "~/wpbl-stats",
          "prompt_id": "38a70925-9d81-4822-a940-3ebe5962e55f",
          "hook_event_name": "Notification",
          "message": "Claude needs your permission",
          "notification_type": "permission_prompt"
        }
        """;

    /// <summary>The same event in the shape the hooks reference documents.</summary>
    private const string DocumentedPermissionPrompt = """
        {
          "session_id": "6f1e2d3c",
          "transcript_path": "~/.claude/projects/wpbl/6f1e2d3c.jsonl",
          "hook_event_name": "Notification",
          "notification_type": "permission_prompt",
          "notification_title": "Claude Code",
          "notification_message": "Claude needs your permission to use Bash"
        }
        """;

    private FakeHealthchecks _healthchecks = null!;
    private string _work = null!;

    public async Task InitializeAsync()
    {
        _healthchecks = await FakeHealthchecks.StartAsync();
        _work = Directory.CreateTempSubdirectory("quarantine-stall-alert").FullName;
    }

    public async Task DisposeAsync()
    {
        await _healthchecks.DisposeAsync();
        try
        {
            Directory.Delete(_work, recursive: true);
        }
        catch (IOException)
        {
            // A temp directory that outlives the test costs nothing.
        }
    }

    /// <summary>One notification, delivered the way Claude Code delivers one: on stdin.</summary>
    private (int Exit, string Output) Notify(string payload, string env = "HEALTHCHECKSIO_RW_API_KEY=test-key\n")
    {
        var envFile = Path.Combine(_work, "env");
        File.WriteAllText(envFile, env);

        var start = new ProcessStartInfo("bash", [Path.Combine(Repository.Root(), "scripts", "quarantine-stall-alert.sh")])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _work,
        };
        start.Environment["WPBL_ENV_FILE"] = envFile;
        start.Environment["QUARANTINE_WATCH_API_BASE"] = _healthchecks.ApiBase;
        start.Environment["QUARANTINE_WATCH_STALL_CHECK"] = "wpbl quarantine session";
        // tmux is not running here, and a hook that only works inside one would be a hook
        // that never fires when it is run by hand to prove it works.
        start.Environment.Remove("TMUX_PANE");

        using var process = Process.Start(start)!;
        process.StandardInput.Write(payload);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private RecordedPing[] Alerts() => [.. _healthchecks.Alerts];

    [Fact]
    public void APermissionPrompt_TurnsTheSwitchRedAndSaysWhatIsWaiting()
    {
        var (exit, _) = Notify(PermissionPrompt);

        Assert.Equal(0, exit);
        var red = Assert.Single(Alerts(), alert => alert.Type == "fail");

        // Everything a person woken by this needs before they can act: that it is stuck,
        // what on, and where to go and look.
        Assert.Contains("permission_prompt", red.Body);
        Assert.Contains("Claude needs your permission", red.Body);
        Assert.Contains("0bbd03a6.jsonl", red.Body);
        Assert.Contains("quarantine-watch.sh", red.Body);
    }

    [Fact]
    public void ThePayloadShapeTheDocumentationDescribes_IsReadToo()
    {
        // The two shapes differ only in the name of the field that says what is being
        // waited on, and that field is the entire point of the alert. Whichever way a
        // future version settles it, the alert keeps its contents.
        Notify(DocumentedPermissionPrompt);

        var red = Assert.Single(Alerts(), alert => alert.Type == "fail");
        Assert.Contains("Claude needs your permission to use Bash", red.Body);
    }

    [Fact]
    public void ASecondStall_IsAsLoudAsTheFirst()
    {
        // healthchecks.io notifies on a change of *status*, not on a ping, so a /fail
        // against a check that is already down mails nobody — the same trap the quarantine
        // switch itself hit. So each alert re-arms: green, then red. The green half has to
        // say that nothing was resolved, or the pair reads as a switch that flapped.
        Notify(PermissionPrompt);

        var alerts = Alerts();
        Assert.Equal(["success", "fail"], alerts.Select(alert => alert.Type));
        Assert.Contains("Nothing has been resolved", alerts[0].Body);
    }

    [Fact]
    public void TheCheckItRaises_IsAttachedToEveryIntegrationOnTheAccount()
    {
        // A check created through the API without `channels` is assigned to no integrations
        // at all: it would go red, correctly, in a dashboard nobody has open.
        Notify(PermissionPrompt);

        var created = Assert.Single(_healthchecks.Created);
        Assert.Equal("wpbl quarantine session", created.Name);
        Assert.Equal("*", created.Channels);
        // An upsert rather than a create, or every stall would leave another check behind.
        Assert.Equal(["name"], created.Unique ?? []);
    }

    [Fact]
    public void TheCheckItRaises_NeverGoesRedOnItsOwnSchedule()
    {
        // This is not a dead-man's switch: the session it watches is meant to be silent for
        // weeks at a time, and a period short enough to mean anything would page a human
        // every time nothing was wrong. It only ever has something to say.
        Notify(PermissionPrompt);

        var created = Assert.Single(_healthchecks.Created);
        Assert.Equal(31536000, created.Timeout);
    }

    [Fact]
    public void APayloadItCannotRead_StillRaisesTheAlarm()
    {
        // That a human is needed at all is the entire message; the details are decoration.
        // A hook that fell over on an unfamiliar payload would restore the silence.
        var (exit, _) = Notify("not json at all");

        Assert.Equal(0, exit);
        Assert.Contains(Alerts(), alert => alert.Type == "fail");
    }

    [Fact]
    public void NoApiKey_SaysSoRatherThanReturningQuietly()
    {
        // Claude Code discards a hook's exit code and output, so this lands in the session
        // transcript and nowhere else — but a silent return would leave the watcher looking
        // installed and doing nothing, which is the state this whole file is about.
        var (exit, output) = Notify(PermissionPrompt, env: "\n");

        Assert.NotEqual(0, exit);
        Assert.Contains("HEALTHCHECKSIO_RW_API_KEY", output);
        Assert.Empty(Alerts());
    }
}
