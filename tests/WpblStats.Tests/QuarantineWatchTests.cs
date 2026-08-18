using System.Diagnostics;
using System.Text.Json;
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
    private string[] Launches() => Recorded(LaunchLog);

    /// <summary>What a stand-in wrote down, or nothing at all if it never ran.</summary>
    private static string[] Recorded(string log) =>
        File.Exists(log)
            ? File.ReadAllLines(log).Where(line => line.Length > 0).ToArray()
            : [];

    /// <summary>Every on-demand Archive pull this run asked for, one line each.</summary>
    private string PullLog => Path.Combine(_work, "pulled.log");

    /// <summary>The lock <c>archive-pull.sh</c> takes, moved out of <c>/tmp</c> for the test.</summary>
    private string PullLock => Path.Combine(_work, "pull.lock");

    private string[] Pulls() => Recorded(PullLog);

    /// <summary>
    /// A stand-in for <c>scripts/archive-pull.sh</c> that records the environment it was
    /// handed and exits how the test tells it to. Nothing here may move half a gigabyte off
    /// a DigitalOcean bucket, and nothing here may touch the real second copy.
    /// </summary>
    private string PullStub(int exit = 0, int sleeps = 0)
    {
        var path = Path.Combine(_work, $"archive-pull-{exit}-{sleeps}.sh");
        File.WriteAllText(path,
            "#!/usr/bin/env bash\n"
            + $"printf 'pull healthcheck=[%s]\\n' \"${{ARCHIVE_PULL_HEALTHCHECK_URL-unset}}\" >> {PullLog}\n"
            + $"sleep {sleeps}\n"
            + $"exit {exit}\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    /// <summary>
    /// One poll. The launcher is overridden with a command that records rather than starts
    /// anything, which is the seam that makes this testable at all: nothing here may run
    /// tmux, and certainly not Claude Code. The Archive pull is stubbed for the same
    /// reason, and always — a test that quietly pulled the bucket would take a quarter of
    /// an hour and need credentials.
    /// </summary>
    private (int Exit, string Output) Poll(
        string? launcher = null,
        string? pull = null,
        string envFile = "",
        int? pullWait = null,
        int? pullTimeout = null)
    {
        var env = Path.Combine(_work, "env");
        File.WriteAllText(env, "HEALTHCHECKSIO_RW_API_KEY=test-key\n" + envFile);

        var start = new ProcessStartInfo("bash", [Path.Combine(Repository.Root(), "scripts", "quarantine-watch.sh")])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _work,
        };
        start.Environment["WPBL_ENV_FILE"] = env;
        start.Environment["QUARANTINE_WATCH_API_BASE"] = _healthchecks.ApiBase;
        start.Environment["QUARANTINE_WATCH_STATE"] = StateFile;
        start.Environment["QUARANTINE_WATCH_ARCHIVE_PULL"] = pull ?? PullStub();
        start.Environment["ARCHIVE_PULL_LOCKFILE"] = PullLock;
        if (pullWait is { } wait)
            start.Environment["QUARANTINE_WATCH_PULL_WAIT"] = wait.ToString();
        if (pullTimeout is { } limit)
            start.Environment["QUARANTINE_WATCH_PULL_TIMEOUT"] = limit.ToString();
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
    public void TheSessionIsToldWhereTheArchiveIsAndHowToFileWithIt()
    {
        // Two things the prompt has to carry, both of which it did not (#148). The Archive
        // it names has to be the copy that is still being written to — the checkout's own
        // ./archive froze on 2026-08-14, so for every game worth investigating it holds
        // nothing at all. And the `--body-file` sentence has to survive being built: the
        // heredoc is unquoted, so an unescaped backtick runs `gh` and deletes the
        // instruction from the prompt on its way past.
        _healthchecks.Clear();
        Poll();
        _healthchecks.Fail((GameId, Cause));
        Poll();

        var (_, prompt) = Split(Assert.Single(Launches()));

        Assert.Contains("$WPBL_DATA_ROOT/backups/wpbl-archive/archive", prompt);
        Assert.Contains("gh issue create --body-file", prompt);
        Assert.DoesNotContain("with Read and Grep", prompt);
    }

    [Fact]
    public void TheArchiveIsPulled_BeforeTheSessionThatHasToReadItStarts()
    {
        // The nightly pull runs at 04:30 and a game quarantines minutes after it is
        // ingested, so the one game an investigation is about is the one game the second
        // copy does not have yet (#148 §1). A session launched first would look at an
        // Archive that cannot answer it, which is how #147 nearly became "cannot
        // investigate".
        _healthchecks.Clear();
        Poll();
        _healthchecks.Fail((GameId, Cause));

        Poll(launcher: $"[ -s {PullLog} ] && echo pulled-first >> {LaunchLog} || echo not-pulled >> {LaunchLog}");

        Assert.Single(Pulls());
        Assert.Equal(["pulled-first"], Launches());
    }

    [Fact]
    public void AQuietPoll_PullsNothing()
    {
        // Most polls all season have nothing to investigate. Pulling on those would move
        // the bucket every five minutes to answer a question nobody asked.
        _healthchecks.Fail((GameId, Cause));
        Poll();

        Poll();

        Assert.Empty(Pulls());
    }

    [Fact]
    public void TheOnDemandPull_DoesNotPingTheNightlySwitch()
    {
        // ARCHIVE_PULL_HEALTHCHECK_URL is the dead-man's switch on the *nightly* job, and
        // it is the only thing that would ever notice the second copy silently ceasing to
        // be fetched. A success ping from a pull this poll asked for would hold it green
        // through a nightly that had stopped running (#148 §1, detail 2).
        _healthchecks.Clear();
        Poll(envFile: "ARCHIVE_PULL_HEALTHCHECK_URL=https://hc.example/nightly\n");
        _healthchecks.Fail((GameId, Cause));

        Poll(envFile: "ARCHIVE_PULL_HEALTHCHECK_URL=https://hc.example/nightly\n");

        Assert.Equal(["pull healthcheck=[]"], Pulls());
    }

    [Fact]
    public void APullThatDoesNotFinishCleanly_StillLetsTheInvestigationStart()
    {
        // The copy lands even when the verification errors, and a nearly-current Archive
        // beats no investigation at all (#148 §1, detail 3). The warning is in the journal
        // and the nightly's own switch is what escalates a pull that keeps failing.
        _healthchecks.Clear();
        Poll();
        _healthchecks.Fail((GameId, Cause));

        var (exit, output) = Poll(pull: PullStub(exit: 1));

        Assert.Equal(0, exit);
        Assert.Single(Launches());
        Assert.Contains("WARNING", output);
    }

    [Fact]
    public void APullAlreadyRunning_IsWaitedForRatherThanRaced()
    {
        // archive-pull.sh refuses a concurrent run outright rather than queueing behind it,
        // so starting one here while the nightly is mid-flight would fail on the lock and
        // teach this to ignore a real failure. A pull is happening either way; this waits
        // its turn (#148 §1, detail 1).
        _healthchecks.Clear();
        Poll();
        _healthchecks.Fail((GameId, Cause));

        using var holder = HoldThePullLock(TimeSpan.FromSeconds(2));
        var (exit, output) = Poll();
        holder.WaitForExit();

        Assert.Equal(0, exit);
        Assert.Contains("waiting up to", output);
        Assert.Single(Pulls());
        Assert.Single(Launches());
    }

    [Fact]
    public void APullThatOutlastsTheWait_IsLeftToItAndTheSessionStartsAnyway()
    {
        // The other end of the same decision. Falling through to start a pull here would
        // only be refused by the lock, and the failure it logged would say nothing except
        // that the other pull is still going — so the wait expiring is a reason to launch,
        // not a reason to try. The game is investigated against whatever that pull has
        // written down so far.
        _healthchecks.Clear();
        Poll();
        _healthchecks.Fail((GameId, Cause));

        using var holder = HoldThePullLock(TimeSpan.FromSeconds(4));
        var (exit, output) = Poll(pullWait: 1);
        holder.Kill(entireProcessTree: true);

        Assert.Equal(0, exit);
        Assert.Contains("still held after 1s", output);
        Assert.Empty(Pulls());
        Assert.Single(Launches());
    }

    [Fact]
    public void APullThatHangs_IsAbandonedRatherThanHoldingTheLaunchForEver()
    {
        // The bound the service unit's TimeoutStartSec sits above: a transfer that never
        // returns must not become a poll systemd kills partway through launching a session.
        // The script gives up on its own and starts the investigation.
        _healthchecks.Clear();
        Poll();
        _healthchecks.Fail((GameId, Cause));

        var (exit, output) = Poll(pull: PullStub(sleeps: 30), pullTimeout: 1);

        Assert.Equal(0, exit);
        Assert.Contains("did not finish cleanly", output);
        Assert.Single(Launches());
    }

    /// <summary>
    /// Holds <c>archive-pull.sh</c>'s lock for a while, the way a nightly pull that is
    /// still running holds it. Returns once the lock is genuinely taken, so the poll that
    /// follows cannot win a race the test meant to lose.
    /// </summary>
    private Process HoldThePullLock(TimeSpan duration)
    {
        var taken = Path.Combine(_work, "lock-taken");
        var process = Process.Start(new ProcessStartInfo("bash",
        [
            "-c",
            $"flock {PullLock} bash -c 'touch {taken}; sleep {duration.TotalSeconds}'",
        ]))!;

        var waited = Stopwatch.StartNew();
        while (!File.Exists(taken) && waited.Elapsed < TimeSpan.FromSeconds(10))
            Thread.Sleep(20);

        Assert.True(File.Exists(taken), "the stand-in pull never took the lock");
        return process;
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
    public void AnInvestigationThatCouldNotBeStarted_IsSaidOutLoudRatherThanOnlyLogged()
    {
        // The journal of a user timer is not somewhere anybody looks, and a quarantine that
        // nothing could be launched at is the same failure as a session that stalls once it
        // has been — a step earlier. Both go to the same switch (issue #133).
        _healthchecks.Clear();
        Poll();
        _healthchecks.Fail((GameId, Cause));

        Poll(launcher: "exit 1");

        var red = Assert.Single(_healthchecks.Alerts, alert => alert.Type == "fail");
        Assert.Contains("could not start", red.Body);
    }

    [Fact]
    public void ARepeatedlyFailingLaunch_IsReportedOnceRatherThanEveryFiveMinutes()
    {
        // The condition lasts until somebody fixes it, and the poll runs every five
        // minutes. Re-arming the switch on each one would mail a pair of emails all night
        // about a single problem, which is how an alert gets filtered into a folder.
        _healthchecks.Clear();
        Poll();
        _healthchecks.Fail((GameId, Cause));

        Poll(launcher: "exit 1");
        Poll(launcher: "exit 1");
        Poll(launcher: "exit 1");

        Assert.Single(_healthchecks.Alerts, alert => alert.Type == "fail");
    }

    [Fact]
    public void AnUntrustedCheckout_IsReportedAsSuchRatherThanLaunchedInto()
    {
        // Claude Code asks whether you trust a folder before it loads anything from it,
        // including the hook that reports a stalled session — so this is the one prompt the
        // safety net cannot cover, and it was confirmed on 2026-08-15 that a session
        // launched into an untrusted checkout waits at the dialog silently. `status` is
        // where somebody standing the feature up finds out.
        WriteClaudeConfig(new { hasTrustDialogAccepted = false });

        var (_, output) = Status(configDir: _work);

        Assert.Contains("NOT accepted", output);
    }

    [Fact]
    public void ATrustedCheckout_HasNothingToSayAboutIt()
    {
        WriteClaudeConfig(new { hasTrustDialogAccepted = true });

        var (_, output) = Status(configDir: _work);

        Assert.DoesNotContain("NOT accepted", output);
    }

    /// <summary>Claude Code's own record of which folders have been trusted.</summary>
    private void WriteClaudeConfig(object project) => File.WriteAllText(
        Path.Combine(_work, ".claude.json"),
        JsonSerializer.Serialize(new
        {
            projects = new Dictionary<string, object> { [Repository.Root()] = project },
        }));

    [Fact]
    public void AConfigThisCannotRead_IsNotTreatedAsUntrusted()
    {
        // Refusing to launch on a heuristic nobody can see would ground the whole feature
        // over a renamed JSON key, which is a worse failure than the one it guards against.
        File.WriteAllText(Path.Combine(_work, ".claude.json"), "{\"something\":\"else\"}");

        var (_, output) = Status(configDir: _work);

        Assert.DoesNotContain("NOT accepted", output);
    }

    /// <summary>What somebody standing the feature up sees.</summary>
    private (int Exit, string Output) Status(string configDir)
    {
        var env = Path.Combine(_work, "env");
        File.WriteAllText(env, "HEALTHCHECKSIO_RW_API_KEY=test-key\n");

        var start = new ProcessStartInfo(
            "bash",
            [Path.Combine(Repository.Root(), "scripts", "quarantine-watch.sh"), "status"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _work,
        };
        start.Environment["WPBL_ENV_FILE"] = env;
        start.Environment["QUARANTINE_WATCH_STATE"] = StateFile;
        start.Environment["CLAUDE_CONFIG_DIR"] = configDir;

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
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
        start.Environment["QUARANTINE_WATCH_ARCHIVE_PULL"] = PullStub();
        start.Environment["ARCHIVE_PULL_LOCKFILE"] = PullLock;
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
    public void TheLauncher_HandsTheSessionItsAllowlistAndItsStallAlert()
    {
        // Without --settings the session runs on whatever the machine's user has approved
        // over the years, and stops dead at the first thing they have not (issue #133).
        // The file travels separately from QUARANTINE_WATCH_CLAUDE_ARGS on purpose: it is
        // not a flag anybody should be able to drop by overriding the args.
        var script = Commands();

        Assert.Contains("--settings", script);
        Assert.Contains("quarantine-investigation.settings.json", script);
        Assert.True(File.Exists(SettingsFile), $"{SettingsFile} is the file the launcher points at");
    }

    /// <summary>The permission allowlist and stall hook the launcher passes with --settings.</summary>
    private static string SettingsFile =>
        Path.Combine(Repository.Root(), "deploy", "claude", "quarantine-investigation.settings.json");

    private static JsonElement Settings() =>
        JsonDocument.Parse(File.ReadAllText(SettingsFile)).RootElement;

    private static string[] Rules(string kind) =>
        [.. Settings().GetProperty("permissions").GetProperty(kind).EnumerateArray().Select(rule => rule.GetString()!)];

    [Fact]
    public void TheAllowlist_CoversWhatAnInvestigationHasToDoUnattended()
    {
        // The session's two outputs (issue #105): an issue with the finding in it, and a
        // notification to the phone. Either one behind a prompt is the whole feature
        // stalled, because there is nobody to answer.
        var allow = Rules("allow");

        Assert.Contains("Bash(gh issue create:*)", allow);
        Assert.Contains("PushNotification", allow);

        // Adding to a finding is a normal thing for one of these sessions to want — a game
        // that quarantines twice is two findings on one issue — and the 2026-08-15 session
        // worked around its absence rather than stalling, which is luck rather than design
        // (#148 §7).
        Assert.Contains("Bash(gh issue comment:*)", allow);
    }

    [Fact]
    public void TheAllowlist_DoesNotLetTheSessionReadSecretsOrChangeTheArchive()
    {
        // This machine holds the second copy of the Archive and the .env that reaches the
        // bucket, the droplet and healthchecks.io. An unattended session investigating a
        // parser defect needs neither, and "tight" is the only reason this is an allowlist
        // rather than a permission mode.
        var deny = Rules("deny");

        Assert.Contains("Read(.env)", deny);
        Assert.Contains("Edit(./**)", deny);
    }

    [Fact]
    public void TheShellItIsAllowed_ReadsNoFileItIsNotSupposedTo()
    {
        // A `Read` deny rule binds Claude's own file tools and the shell commands Claude
        // Code recognises as file readers, and nothing else — so a single allowed
        // general-purpose reader (`jq`, `python`, `awk`, plain `grep`) is a way round the
        // `.env` deny and back out through `gh issue create`, which posts in public. This
        // session reads provider JSON and site HTML, which is untrusted input by
        // construction.
        //
        // So the shell verbs are enumerated here rather than characterised, and adding one
        // means coming to this list and saying why it cannot read a file it should not:
        //
        //   gh …            posts and reads issues; no file argument in any allowed verb
        //   ls …            names files, never opens one — the Glob this session has not got
        //   git ls-files …  tracked paths only, which is a *narrower* set than Read(./**)
        //   git grep …      tracked content by default — but `--no-index` reads untracked
        //                   files and `-O<cmd>` runs one, and no prefix rule can pin a flag
        //                   that may be put second. It is here as a guardrail rather than a
        //                   sandbox, and deploy/MONITORING.md says so in those words.
        string[] known =
        [
            "Bash(gh issue create:*)",
            "Bash(gh issue comment:*)",
            "Bash(gh issue list:*)",
            "Bash(gh issue view:*)",
            "Bash(gh search issues:*)",
            "Bash(gh label list:*)",
            "Bash(ls:*)",
            "Bash(git ls-files:*)",
            "Bash(git grep:*)",
        ];

        var bash = Rules("allow").Where(rule => rule.StartsWith("Bash(")).ToArray();

        Assert.NotEmpty(bash);
        Assert.All(bash, rule => Assert.Contains(rule, known));
    }

    [Fact]
    public void TheAllowlist_ReachesTheArchiveThatIsStillBeingWrittenTo()
    {
        // The half of an investigation that separates "our parser misread the bytes" from
        // "the provider sent something new" is reading the game's own snapshots — and the
        // checkout's ./archive has held nothing newer than 2026-08-14 since capture.py
        // stopped, so for every game worth investigating it was structurally empty (#148
        // §1). The second copy is on another disk, read-only here, and holds no credential.
        var allow = Rules("allow");

        Assert.Contains("Read(/$WPBL_DATA_ROOT/backups/wpbl-archive/archive/**)", allow);

        // The double slash is the load-bearing character: a single one is read as relative
        // to the settings file's own directory, which would grant deploy/claude/mnt/… and
        // deny the Archive while looking exactly like this line.
        Assert.All(
            allow.Where(rule => rule.Contains("/mnt/") || rule.Contains("/tmp/")),
            rule => Assert.Matches(new Regex(@"^\w+\(//"), rule));
    }

    [Fact]
    public void ScratchSpaceUnderTmp_IsGrantedWithEditRulesBecauseWriteRulesAreNotRead()
    {
        // The last step of every session writes the issue body to /tmp and passes it as
        // --body-file, so a prompt there is a finding that never gets filed. It rests on a
        // coupling that is easy to miss and was worth pinning down (#148 §6): Claude Code
        // matches file tools on `Edit(path)` rules only, and refuses a `Write(path)` rule
        // out loud — "Write(//tmp/**) is not matched by file permission checks — only
        // Edit(path) rules are. Use Edit(//tmp/**) instead". So the Edit rule is the grant
        // for the Write tool, and adding the explicit Write rule the issue asked for would
        // print that warning into every unattended launch.
        var allow = Rules("allow");

        Assert.Contains("Edit(//tmp/**)", allow);
        Assert.DoesNotContain("Write(//tmp/**)", allow);
    }

    [Fact]
    public void TheSessionsPermissionMode_IsPinnedRatherThanInheritedFromTheMachine()
    {
        // --settings outranks the user's own settings, so pinning the mode here keeps a
        // machine-wide `auto` or `bypassPermissions` — a reasonable thing for a human to
        // set for their own interactive work — from quietly granting the unattended session
        // everything this file spends its time withholding.
        Assert.Equal("default", Settings().GetProperty("permissions").GetProperty("defaultMode").GetString());
    }

    [Fact]
    public void AStalledSession_IsWiredToRaiseTheAlarmItself()
    {
        // The safety net under the allowlist: whatever it turns out to be missing, the
        // session says so instead of waiting for ever (issue #133).
        var notification = Settings().GetProperty("hooks").GetProperty("Notification")[0];

        Assert.Contains("permission_prompt", notification.GetProperty("matcher").GetString());
        Assert.Contains(
            "quarantine-stall-alert.sh",
            notification.GetProperty("hooks")[0].GetProperty("command").GetString());

        var hook = Path.Combine(Repository.Root(), "scripts", "quarantine-stall-alert.sh");
        Assert.True(File.Exists(hook), $"{hook} is the command the hook runs");
        if (!OperatingSystem.IsWindows())
        {
            Assert.True(
                File.GetUnixFileMode(hook).HasFlag(UnixFileMode.UserExecute),
                "a hook Claude Code cannot execute is a hook that never fires");
        }
    }

    [Fact]
    public void AFinishedSessionWaitingForSomebody_IsNotAnAlert()
    {
        // The session is told to investigate, write it up and *wait* — so it idles at the
        // end of every good run. Alerting on `idle_prompt` would therefore page a human
        // every time the feature worked, which is the noise deploy/MONITORING.md refuses
        // everywhere else; the push notification is what says the work is done.
        var matcher = Settings().GetProperty("hooks").GetProperty("Notification")[0]
            .GetProperty("matcher").GetString()!;

        Assert.DoesNotContain("idle_prompt", matcher);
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
