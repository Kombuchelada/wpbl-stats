using System.Diagnostics;
using System.IO.Compression;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// <c>scripts/ship.sh</c> — the only path to production since CI left GitHub (#243, #246).
///
/// <para>
/// What it guards is the deploy gate, and the deploy gate is the archive gate: a commit
/// reaches the droplet only once it is on <c>origin/main</c> and carries a green
/// <c>local/check</c> that ran the archive reconciliation. That contract used to live in
/// the workflow's <c>needs: [test, reconcile-archive]</c> and in the policy test that read
/// it; now it lives in a shell script, so it is proved by running that script.
/// </para>
///
/// <para>
/// The script is run for real, in a throwaway repository with a bare <c>origin</c>, with
/// <c>gh</c>, <c>docker</c> and <c>ssh</c> replaced by stubs first on <c>PATH</c> that
/// record what they were asked to do. Nothing here builds an image or reaches the box.
/// </para>
/// </summary>
public sealed class ShipScriptTests : IDisposable
{
    private const string TokenOnStdin = "ghp_a-token-the-caller-happened-to-have";

    private readonly string _work;
    private readonly string _origin;
    private readonly string _upstream;
    private readonly string _repo;
    private readonly string _bin;
    private readonly string _gitConfig;

    public ShipScriptTests()
    {
        _work = Directory.CreateTempSubdirectory("ship").FullName;
        _origin = Path.Combine(_work, "origin.git");
        _upstream = Path.Combine(_work, "upstream");
        _repo = Path.Combine(_work, "repo");
        _bin = Path.Combine(_work, "bin");
        _gitConfig = Path.Combine(_work, "gitconfig");
        Directory.CreateDirectory(Path.Combine(_work, "status"));
        Directory.CreateDirectory(_bin);
        // The developer's own git config is not this test's: a signing key, a global hooks
        // path or a fetch setting would change what a commit, a fetch or a worktree does here.
        File.WriteAllText(_gitConfig, "[user]\n\tname = test\n\temail = test@example.invalid\n");

        Git(_work, "init", "--quiet", "--bare", "--initial-branch=main", _origin);
        Git(_work, "clone", "--quiet", _origin, _upstream);
        Commit(_upstream, "first");
        Git(_upstream, "push", "--quiet", "origin", "HEAD:main");
        Git(_work, "clone", "--quiet", _origin, _repo);

        Stub("gh", """
            # local_check_read asks for repos/{owner}/{repo}/commits/<sha>/status; answer
            # only for the commit a verdict was recorded on, as GitHub would.
            sha="${2#repos/\{owner\}/\{repo\}/commits/}"; sha="${sha%/status}"
            printf 'gh %s\n' "$*" >> "$WORK/calls.log"
            [ ! -f "$WORK/status/$sha" ] || cat "$WORK/status/$sha"
            """);
        Stub("docker", """
            if [ "$1" = build ]; then
                # The commit the build context is checked out at, so the test can see
                # the image came from the shipped commit and not from the working tree.
                printf 'docker %s\tcontext=%s\n' "$*" "$(git -C "${@: -1}" rev-parse HEAD)" >> "$WORK/calls.log"
            else
                printf 'docker %s\n' "$*" >> "$WORK/calls.log"
            fi
            [ "$1" != save ] || printf 'image bytes of %s' "$2"
            """);
        Stub("ssh", """
            # Logged after stdin closes, so the line lands after the `docker save` feeding it.
            in="$(mktemp -p "$WORK" ssh-stdin.XXXXXX)"
            cat > "$in"
            printf 'ssh %s\tstdin=%s\n' "$*" "$in" >> "$WORK/calls.log"
            """);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_work, recursive: true);
        }
        catch (IOException)
        {
            // A temp directory that outlives the test costs nothing.
        }
    }

    private void Stub(string name, string body)
    {
        var path = Path.Combine(_bin, name);
        File.WriteAllText(path, "#!/usr/bin/env bash\n" + body + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path,UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private void IsolateGitConfig(ProcessStartInfo start)
    {
        start.Environment["GIT_CONFIG_GLOBAL"] = _gitConfig;
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
    }

    private string Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git", args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = directory,
        };
        IsolateGitConfig(start);

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
        return output.Trim();
    }

    private string Commit(string directory, string message)
    {
        File.WriteAllText(Path.Combine(directory, "commit.txt"), message);
        Git(directory, "add", "commit.txt");
        Git(directory, "commit", "--quiet", "-m", message);
        return Git(directory, "rev-parse", "HEAD");
    }

    /// <summary>Records what <c>local/check</c> said about <paramref name="sha"/>, as <c>local_check_read</c> prints it.</summary>
    private void Verdict(string sha, string state, string description) =>
        File.WriteAllText(Path.Combine(_work, "status", sha), $"{state}\t{description}\n");

    private (int Exit, string Output) Ship(params string[] args)
    {
        var start = new ProcessStartInfo("bash", [Path.Combine(Repository.Root(), "scripts", "ship.sh"), .. args])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _repo,
        };
        start.Environment["PATH"] = _bin + Path.PathSeparator + start.Environment["PATH"];
        start.Environment["WORK"] = _work;
        start.Environment.Remove("WPBL_SHIP_HOST");
        IsolateGitConfig(start);

        using var process = Process.Start(start)!;
        // Whatever the caller's stdin holds must never reach deploy.sh, which would read
        // it as a registry token and try to log in with it.
        try
        {
            process.StandardInput.WriteLine(TokenOnStdin);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // It refused before reading anything; that is fine.
        }
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    /// <summary>Every docker and ssh call, in order, as "argv" and the extra field the stub logged.</summary>
    private (string Call, string Extra)[] DockerAndSsh()
    {
        var log = Path.Combine(_work, "calls.log");
        if (!File.Exists(log))
            return [];
        return [.. File.ReadAllLines(log)
            .Where(line => line.StartsWith("docker ", StringComparison.Ordinal) || line.StartsWith("ssh ", StringComparison.Ordinal))
            .Select(line => line.Split('\t') is [var call, var extra] ? (call, extra) : (line, ""))];
    }

    /// <summary>The file the ssh stub saved that call's stdin to.</summary>
    private static string StdinOf((string Call, string Extra) ssh) => ssh.Extra["stdin=".Length..];

    [Theory]
    [InlineData("unmerged", "is not on origin/main")]
    [InlineData("no status", "no local/check")]
    [InlineData("failed", "says failure")]
    [InlineData("archive gate skipped", "did not run the archive gate")]
    // check.sh's zero-tests guard should never post this; the reader does not trust it to.
    [InlineData("archive gate 0", "did not run the archive gate")]
    // Only Homelab holds the nightly mirror. The devbox holds a one-off copy at the same
    // path that nothing refreshes, so its gate is a green that compared a build to stale
    // data (#244 review).
    [InlineData("gate off homelab", "was not run on Homelab")]
    public void ACommitWithoutAGreenArchiveGatedCheckOnMain_IsRefusedBeforeDockerOrSsh(string case_, string reason)
    {
        // The four ways a commit falls short of the deploy gate. The gate is the archive
        // gate: a check that ran 990 tests but skipped the reconciliation (no mirror on
        // the machine that ran it) is green and still not shippable, because the archive
        // gate is the only thing that compares a build against the real corpus.
        Git(_repo, "fetch", "--quiet");
        var main = Git(_repo, "rev-parse", "origin/main");
        var sha = main;
        switch (case_)
        {
            case "unmerged":
                sha = Commit(_repo, "on a branch nobody merged");
                Verdict(sha, "success", "homelab · 990 tests · archive gate 259");
                break;
            case "failed":
                Verdict(sha, "failure", "homelab · tests failed: 3 of 990");
                break;
            case "archive gate skipped":
                Verdict(sha, "success", "laptop · 990 tests · archive gate skipped");
                break;
            case "archive gate 0":
                Verdict(sha, "success", "homelab · 990 tests · archive gate 0");
                break;
            case "gate off homelab":
                Verdict(sha, "success", "devbox · 990 tests · archive gate 259");
                break;
        }

        var (exit, output) = Ship(sha);

        Assert.NotEqual(0, exit);
        Assert.Contains(reason, output);
        Assert.Empty(DockerAndSsh());
    }

    [Theory]
    [InlineData(false, "web", "deploy@wpbl-stats-1 /opt/wpbl-stats/deploy/deploy.sh")]
    [InlineData(true, "capture", "root@wpbl-stats-1 /opt/wpbl-stats/deploy/capture.sh")]
    public void AGreenCommitOnMain_IsBuiltFromItself_LoadedOnTheBox_AndDeployedWithNoToken(
        bool capture, string target, string deploy)
    {
        // main has moved on GitHub since this checkout last fetched: the default is the
        // tip the box will fetch, not whatever this clone remembers.
        var tip = Commit(_upstream, "merged since the last fetch");
        Git(_upstream, "push", "--quiet", "origin", "HEAD:main");
        Verdict(tip, "success", "homelab · 990 tests · archive gate 259");
        // And the working tree is not what ships.
        File.WriteAllText(Path.Combine(_repo, "commit.txt"), "an edit nobody committed");

        var (exit, output) = Ship(capture ? ["--capture"] : []);

        Assert.True(exit == 0, output);
        var tag = $"ghcr.io/kombuchelada/wpbl-stats/{target}:sha-{tip}";
        var calls = DockerAndSsh();
        Assert.Equal(4, calls.Length);

        // The tag is the contract with deploy.sh and capture.sh, which rebuild it from the
        // sha they are given and look for it in the box's image cache.
        Assert.StartsWith($"docker build --target {target} -t {tag} ", calls[0].Call);
        Assert.Equal($"context={tip}", calls[0].Extra);

        Assert.Equal($"docker save {tag}", calls[1].Call);
        Assert.Equal("ssh deploy@wpbl-stats-1 gunzip | docker load", calls[2].Call);
        using (var gz = new GZipStream(File.OpenRead(StdinOf(calls[2])), CompressionMode.Decompress))
        using (var reader = new StreamReader(gz))
            Assert.Equal($"image bytes of {tag}", reader.ReadToEnd());

        Assert.Equal($"ssh -n {deploy} {tip}", calls[3].Call);
        Assert.Equal("", File.ReadAllText(StdinOf(calls[3])));

        // The temporary checkout it built from is gone.
        Assert.False(Directory.Exists(calls[0].Call.Split(' ')[^1]));
        Assert.Single(Git(_repo, "worktree", "list").Split('\n'));
    }
}
