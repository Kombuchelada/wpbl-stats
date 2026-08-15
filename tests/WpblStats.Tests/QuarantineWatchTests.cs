using System.Diagnostics;
using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// <c>scripts/quarantine-watch.sh</c> — the deterministic poller on Homelab that turns a
/// quarantine into a Claude Code session (issue #105). It runs unattended every few
/// minutes and its whole job is deciding whether *this* poll has something new in it, so
/// every case below is one where getting the answer wrong is either silence about a
/// quarantine or a machine that launches a session every five minutes for ever.
///
/// <para>
/// The script is run for real against <see cref="FakeHealthchecks"/>, with the launcher
/// replaced by a shell one-liner that appends its prompt to a file. What is asserted is
/// therefore what the poller decides, not how it is written.
/// </para>
/// </summary>
public sealed class QuarantineWatchTests : IAsyncLifetime
{
    private const string GameId = "qk2oug9ikob2a1hl";
    private const string OtherGameId = "abc123def456ghi7";
    private const string Cause = "This site's parser found no line for a player the boxscore lists.";

    private FakeHealthchecks _healthchecks = null!;
    private string _work = null!;

    public async Task InitializeAsync()
    {
        _healthchecks = await FakeHealthchecks.StartAsync();
        _work = Directory.CreateTempSubdirectory("quarantine-watch").FullName;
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

    private string StateFile => Path.Combine(_work, "state.json");

    private string LaunchLog => Path.Combine(_work, "launched.log");

    /// <summary>
    /// Every launch this run made, one line per session: the session name, then the prompt.
    /// </summary>
    private string[] Launches() =>
        File.Exists(LaunchLog)
            ? File.ReadAllLines(LaunchLog).Where(line => line.Length > 0).ToArray()
            : [];

    /// <summary>
    /// One poll. The launcher is overridden with a command that records rather than starts
    /// anything, which is the seam that makes this testable at all: nothing here may run
    /// tmux, and certainly not Claude Code.
    /// </summary>
    private (int Exit, string Output) Poll(string? launcher = null)
    {
        var env = Path.Combine(_work, "env");
        File.WriteAllText(env, "HEALTHCHECKSIO_RW_API_KEY=test-key\n");

        var start = new ProcessStartInfo("bash", [Path.Combine(Repository.Root(), "scripts", "quarantine-watch.sh")])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _work,
        };
        start.Environment["WPBL_ENV_FILE"] = env;
        start.Environment["QUARANTINE_WATCH_API_BASE"] = _healthchecks.ApiBase;
        start.Environment["QUARANTINE_WATCH_STATE"] = StateFile;
        // "$1" is the session name and "$2" the prompt — see the script's LAUNCH contract.
        start.Environment["QUARANTINE_WATCH_LAUNCH"] = launcher
            ?? $"printf '%s\\t%s\\n' \"$1\" \"$(printf '%s' \"$2\" | tr '\\n' ' ')\" >> {LaunchLog}";

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    [Fact]
    public void FirstRun_RecordsWhatIsAlreadyQuarantinedWithoutInvestigatingIt()
    {
        // The state file is what "new" is measured against, so the run that creates it has
        // nothing to measure. Without this, installing the timer on a day two games are
        // quarantined opens two sessions about conditions that are already known and may
        // be days old — and a rebuilt droplet replaying the Archive could open a dozen.
        _healthchecks.Fail((GameId, Cause), (OtherGameId, Cause));

        var (exit, output) = Poll();

        Assert.Equal(0, exit);
        Assert.Empty(Launches());
        Assert.Contains("first run", output);
        Assert.True(File.Exists(StateFile));
    }

    [Fact]
    public void ANewQuarantine_LaunchesOneSessionNamingTheGameAndItsCause()
    {
        _healthchecks.Clear();
        Poll();

        _healthchecks.Fail((GameId, Cause));
        var (exit, _) = Poll();

        Assert.Equal(0, exit);
        var launch = Assert.Single(Launches());
        var (session, prompt) = Split(launch);

        // Named for the game, because the session name is the only handle the human has on
        // the phone and in `tmux ls`.
        Assert.Equal($"quarantine-{GameId}", session);

        // The cause classification is where the investigation starts (issue #105), so it
        // travels in the prompt rather than being left for the session to go and find.
        Assert.Contains(GameId, prompt);
        Assert.Contains(Cause, prompt);
        Assert.Contains("/quarantine", prompt);
        Assert.Contains("issue", prompt);
    }

    [Fact]
    public void TheSameGameStillQuarantined_IsNotInvestigatedAgain()
    {
        // The switch re-pings /fail whenever the set changes at all, and the timer polls
        // every few minutes regardless. A poller that acted on the state rather than on
        // the change would open a session every poll until somebody noticed.
        _healthchecks.Clear();
        Poll();
        _healthchecks.Fail((GameId, Cause));
        Poll();

        Poll();
        _healthchecks.Fail((GameId, Cause));
        Poll();

        Assert.Single(Launches());
    }

    [Fact]
    public void ASecondGameJoining_IsInvestigatedAndTheFirstIsNot()
    {
        _healthchecks.Clear();
        Poll();
        _healthchecks.Fail((GameId, Cause));
        Poll();

        // The re-arm's green half, which resolves nothing: acting on it would drop the
        // first game from the state and then re-launch it seconds later when the /fail
        // arrives, which is the one case that turns one event into two sessions.
        _healthchecks.ReArm(2);
        Poll();
        _healthchecks.Fail((GameId, Cause), (OtherGameId, Cause));
        Poll();

        var launches = Launches();
        Assert.Equal(2, launches.Length);
        Assert.Equal($"quarantine-{GameId}", Split(launches[0]).Session);
        Assert.Equal($"quarantine-{OtherGameId}", Split(launches[1]).Session);
    }

    [Fact]
    public void AGameThatRecoveredAndQuarantinedAgain_IsInvestigatedAgain()
    {
        // The dedupe is scoped to one spell of quarantine, not to the game for ever. A
        // game that reconciled and then fell out again is a different finding — and often
        // a more interesting one — so it gets its own session.
        _healthchecks.Clear();
        Poll();
        _healthchecks.Fail((GameId, Cause));
        Poll();
        _healthchecks.Clear();
        Poll();

        _healthchecks.Fail((GameId, Cause));
        Poll();

        Assert.Equal(2, Launches().Length);
    }

    [Fact]
    public void ARearmInProgress_IsNotReadAsTheQuarantineClearing()
    {
        // Same trap as above, seen from the other side: a poll that lands in the gap
        // between the green and the red must change nothing at all.
        _healthchecks.Clear();
        Poll();
        _healthchecks.Fail((GameId, Cause));
        Poll();

        _healthchecks.ReArm(2);
        var (exit, output) = Poll();

        Assert.Equal(0, exit);
        Assert.Single(Launches());
        Assert.Contains("re-arm", output);
    }

    [Fact]
    public void ManyGamesAtOnce_GetOneSessionBetweenThemRatherThanOneEach()
    {
        // A parser regression can quarantine the whole slate at once. One session per game
        // would then start a dozen Claude Code sessions on one laptop, each investigating
        // the same defect; one session that has been told about all of them is both
        // cheaper and likelier to find the common cause.
        _healthchecks.Clear();
        Poll();

        var games = Enumerable.Range(0, 6).Select(i => ($"game{i}", Cause)).ToArray();
        _healthchecks.Fail(games);
        Poll();

        var launch = Assert.Single(Launches());
        var (session, prompt) = Split(launch);
        Assert.StartsWith("quarantine-many-", session);
        Assert.All(games, game => Assert.Contains(game.Item1, prompt));
    }

    [Fact]
    public void AGameWhoseSessionCouldNotBeStarted_IsStillNewNextPoll()
    {
        // The failure mode this closes is the quietest one there is: the launch
        // fails, the warning scrolls past in a journal nobody reads, and the game
        // is written down as known — so nothing investigated it and nothing ever
        // will. It has to stay new until a session actually starts.
        _healthchecks.Clear();
        Poll();
        _healthchecks.Fail((GameId, Cause));

        var (exit, output) = Poll(launcher: "exit 1");

        Assert.Equal(0, exit);
        Assert.Empty(Launches());
        Assert.Contains("WARNING", output);

        Poll();

        Assert.Single(Launches());
    }

    [Fact]
    public void ASettingInTheEnvFile_IsRead()
    {
        // Every other setting this repo has lives in .env, and these were read
        // before .env was sourced — so a configured check name or state file was
        // silently ignored and the poller watched the defaults instead.
        var env = Path.Combine(_work, "env");
        _healthchecks.CheckName = "wpbl-quarantine-staging";
        File.WriteAllText(env, "HEALTHCHECKSIO_RW_API_KEY=test-key\nQUARANTINE_WATCH_CHECK=wpbl-quarantine-staging\n");

        var (exit, output) = PollWithEnvFileAsWritten();

        Assert.Equal(0, exit);
        Assert.DoesNotContain("no check named", output);
    }

    /// <summary>A poll that does not rewrite the env file first.</summary>
    private (int Exit, string Output) PollWithEnvFileAsWritten()
    {
        var start = new ProcessStartInfo("bash", [Path.Combine(Repository.Root(), "scripts", "quarantine-watch.sh")])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _work,
        };
        start.Environment["WPBL_ENV_FILE"] = Path.Combine(_work, "env");
        start.Environment["QUARANTINE_WATCH_API_BASE"] = _healthchecks.ApiBase;
        start.Environment["QUARANTINE_WATCH_STATE"] = StateFile;
        start.Environment["QUARANTINE_WATCH_LAUNCH"] = "true";

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    [Fact]
    public void NothingQuarantined_LaunchesNothingAndSaysSo()
    {
        _healthchecks.Fail((GameId, Cause));
        Poll();
        _healthchecks.Clear();

        var (exit, _) = Poll();

        Assert.Equal(0, exit);
        Assert.Empty(Launches());
    }

    [Fact]
    public void ACheckNobodyHasEverPinged_IsNotAnError()
    {
        // The quarantine switch is the one check on the account for which weeks of silence
        // is the normal state (deploy/MONITORING.md), so a poller that treated "no pings"
        // as a failure would fail every run on a healthy season.
        var (exit, output) = Poll();

        Assert.Equal(0, exit);
        Assert.Empty(Launches());
        Assert.DoesNotContain("ERROR", output);
    }

    [Fact]
    public void AMissingCheck_FailsLoudlyRatherThanQuietlyWatchingNothing()
    {
        // A renamed check, or a key scoped to the wrong project, would otherwise look
        // exactly like a season in which nothing ever goes wrong.
        _healthchecks.CheckName = "something else";

        var (exit, output) = Poll();

        Assert.NotEqual(0, exit);
        Assert.Contains("wpbl quarantine", output);
    }

    [Fact]
    public void TheApiKey_IsSentOnEveryRequest()
    {
        _healthchecks.Fail((GameId, Cause));
        Poll();

        Assert.NotEmpty(_healthchecks.ApiKeys);
        Assert.All(_healthchecks.ApiKeys, key => Assert.Equal("test-key", key));
    }

    [Fact]
    public void TheLauncher_StartsAnInteractiveRemoteControlledSession()
    {
        // The constraint the whole design turns on (issue #105): `claude -p` does not
        // support Remote Control, and PushNotification only reaches the phone over a live
        // Remote Control connection. A headless session would notify Homelab's desktop,
        // where nobody is sitting, and the feature would look like it worked.
        var script = Commands();

        Assert.Contains("--remote-control", script);
        Assert.DoesNotContain("claude -p", script);
        Assert.DoesNotContain("claude --print", script);
    }

    [Fact]
    public void TheLauncher_DetachesRatherThanBlockingThePoll()
    {
        // The poller runs from a systemd timer with a timeout on it. A launcher that waited
        // for the session would hold the unit open for as long as the investigation takes,
        // and the next poll would be skipped or would kill it.
        Assert.Matches(new Regex(@"tmux new-session[^\n]*\s-d\b"), Commands());
    }

    /// <summary>
    /// The script with its comments stripped. Every assertion above is about what it
    /// <em>does</em>; the header names the traps deliberately, and a test reading those as
    /// commands would forbid explaining the thing it forbids.
    /// </summary>
    private static string Commands() =>
        string.Join('\n', File.ReadAllLines(Path.Combine(Repository.Root(), "scripts", "quarantine-watch.sh"))
            .Where(line => !line.TrimStart().StartsWith('#')));

    private static (string Session, string Prompt) Split(string line)
    {
        var parts = line.Split('\t', 2);
        return (parts[0], parts.Length > 1 ? parts[1] : "");
    }
}
