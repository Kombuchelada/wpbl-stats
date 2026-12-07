using System.Diagnostics;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The local gate (issue #243, <c>docs/adr/0013</c>): <c>scripts/check.sh</c> runs the suite
/// and posts its verdict on the commit as the GitHub status <c>local/check</c>, and
/// <c>.githooks/pre-push</c> refuses <c>main</c> anything without a green one. Since GitHub
/// CI went, these two are the whole of what stands between a red commit and production, so
/// their refusals are the contract — and every one of them fails quiet: a gate that ran no
/// tests, a verdict on a tree nobody committed, a hook that waved a push through.
///
/// <para>
/// Both scripts run for real, in a throwaway git repository with a bare one as
/// <c>origin</c>. What they talk to is stubbed first on <c>PATH</c>: <c>gh</c> (nothing here
/// may post a status to the real repository), <c>dotnet</c> (it writes a trx with the counts
/// a test asks for, which is the only thing check.sh reads back) and <c>taskset</c>. Each
/// stub appends its argv to a calls log, which is what the assertions read.
/// </para>
/// </summary>
public sealed class LocalCheckTests : IDisposable
{
    private const string GateFilter = "FullyQualifiedName~ReconciliationTests";

    private readonly string _work;
    private readonly string _repo;
    private readonly string _origin;
    private readonly string _stubs;
    private readonly string _archive;
    private readonly string _gitConfig;

    public LocalCheckTests()
    {
        _work = Directory.CreateTempSubdirectory("local-check").FullName;
        _repo = Path.Combine(_work, "repo");
        _origin = Path.Combine(_work, "origin.git");
        _stubs = Path.Combine(_work, "stubs");
        _archive = Path.Combine(_work, "archive");
        _gitConfig = Path.Combine(_work, "gitconfig");
        Directory.CreateDirectory(_repo);
        Directory.CreateDirectory(Path.Combine(_stubs, "status"));
        Directory.CreateDirectory(_archive);
        // The developer's own git config is not this test's: a signing key or a global
        // hooks path would change what a commit or a push does here.
        File.WriteAllText(_gitConfig, "[user]\n\tname = Test\n\temail = test@example.invalid\n");

        Git(_work, "init", "-q", "--bare", "-b", "main", _origin);
        // Or git itself refuses to delete the bare repository's current branch, and the
        // hook's own refusal of that push would go untested.
        Git(_origin, "config", "receive.denyDeleteCurrent", "ignore");
        Git(_repo, "init", "-q", "-b", "main");
        Git(_repo, "remote", "add", "origin", _origin);
        File.WriteAllText(Path.Combine(_repo, "README"), "a repository\n");
        File.WriteAllText(Path.Combine(_repo, ".gitignore"), "bin/\n");
        Git(_repo, "add", ".");
        Git(_repo, "commit", "-q", "-m", "first");
        Git(_repo, "push", "-q", "origin", "main");

        WriteStubs();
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

    private string CallsLog => Path.Combine(_work, "calls.log");

    private string Head => Git(_repo, "rev-parse", "HEAD").Trim();

    // ---------------------------------------------------------------- check.sh

    [Theory]
    [InlineData("a tracked change")]
    [InlineData("an untracked file")]
    public void ADirtyTree_IsRefused_BeforeAnythingIsPostedOrRun(string dirt)
    {
        // A verdict is keyed by commit, so it can only be true of a tree that *is* the
        // commit. A run over uncommitted edits would paint the commit green for code it
        // does not contain.
        if (dirt == "a tracked change")
            File.AppendAllText(Path.Combine(_repo, "README"), "an edit nobody committed\n");
        else
            File.WriteAllText(Path.Combine(_repo, "new-file.cs"), "// not added\n");

        var (exit, output) = Check();

        Assert.NotEqual(0, exit);
        Assert.Contains("dirty", output);
        Assert.Empty(Calls());
    }

    // A commit status is public, so the verdict opens with a role and never a hostname.
    // "homelab" is what ship.sh trusts, and only the clone that names its mirror in
    // `git config wpbl.archiveGate` may write it. A mirror named any other way is a
    // gate run on some other machine's copy, and says "dev".
    [Theory]
    [InlineData(false, "dev")]
    [InlineData(true, "homelab")]
    public void ACleanRun_PostsPendingThenSuccess_WithBothCounts(bool gateClone, string label)
    {
        Known();
        Answer("suite", executed: 990);
        Answer("gate", executed: 259);
        if (gateClone)
            Git(_repo, "config", "wpbl.archiveGate", _archive);

        var (exit, output) = Check(archive: gateClone ? "" : null);

        Assert.True(exit == 0, output);
        Assert.Equal(
            [("pending", "local/check"), ("success", "local/check")],
            Statuses().Select(s => (s.State, s.Context)));
        // The shape local-check-lib.sh parses: ship.sh and the hook read "archive gate 259"
        // back out of this exact string.
        Assert.Equal($"{label} · 990 tests · archive gate 259", Statuses()[^1].Description);

        // The suite runs on the fixtures and the gate on the archive, as the two CI jobs
        // did: same tests, different corpus, and the archive named only for the gate.
        var dotnet = Calls().Where(c => c.StartsWith("dotnet ")).ToArray();
        Assert.Equal(2, dotnet.Length);
        Assert.DoesNotContain(GateFilter, dotnet[0]);
        Assert.Contains("archive=unset", dotnet[0]);
        Assert.Contains(GateFilter, dotnet[1]);
        Assert.Contains($"archive={_archive}", dotnet[1]);
    }

    [Theory]
    // The suite failed: report it, and do not spend the archive run on a red commit.
    [InlineData(990, 2, 1, null, "tests failed: 2 of 990")]
    // No trx at all: it never got as far as a test (a build error, a crashed host).
    [InlineData(-1, 0, 1, null, "before any test ran")]
    // `dotnet test` exits 0 on zero tests, so a suite that found none is red here or nowhere.
    [InlineData(0, 0, 0, null, "the suite ran no tests")]
    [InlineData(990, 0, 0, "259,3,1", "archive gate failed: 3 of 259")]
    // The zero-tests guard that lived in ci.yml: rename ReconciliationTests and the filter
    // matches nothing, exits 0, and the deploy gate would pass having checked nothing.
    [InlineData(990, 0, 0, "0,0,0", "archive gate ran no tests")]
    // Interrupted mid-run: the pending status must not be left standing for ever.
    [InlineData(990, 0, -2, null, "stopped before a verdict")]
    // Green, but GitHub refused the verdict itself: pending still stands until something
    // replaces it, so the run must not count it as replaced.
    [InlineData(990, 0, 0, "259,0,0", "stopped before a verdict", "success")]
    public void AFailedRun_PostsFailureAndExitsNonzero(
        int executed, int failed, int exit, string? gate, string reason, string? refusedPost = null)
    {
        Known();
        if (refusedPost is not null)
            File.WriteAllText(Path.Combine(_stubs, "refuse-post"), refusedPost);
        Answer("suite", executed, failed, exit);
        if (gate is not null)
        {
            var g = gate.Split(',').Select(int.Parse).ToArray();
            Answer("gate", g[0], g[1], g[2]);
        }

        var (code, output) = Check();

        Assert.NotEqual(0, code);
        var last = Statuses()[^1];
        Assert.Equal(("failure", "local/check"), (last.State, last.Context));
        Assert.StartsWith("dev · ", last.Description);
        Assert.Contains(reason, last.Description);
        Assert.Contains(reason, output);
        if (gate is null)
            Assert.DoesNotContain(Calls(), c => c.Contains(GateFilter));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnknownCommit_IsPushedForTheStatus_AndTheRefRemovedAfter(bool known)
    {
        // GitHub answers a status on a commit it has never seen with a 422, and a branch
        // nobody has pushed is exactly that. So the commit goes up under a ref that is not
        // a branch (it triggers nothing and nobody browses it), the status lands, and the
        // ref goes again — the status survives it.
        if (known)
            Known();
        Answer("suite", executed: 990);
        Answer("gate", executed: 259);

        var (exit, output) = Check();

        Assert.True(exit == 0, output);
        var posts = Calls().Where(c => c.Contains("/statuses/")).ToArray();
        Assert.Equal(2, posts.Length);
        Assert.All(posts, post => Assert.EndsWith(known ? "ref=absent" : "ref=present", post));
        Assert.Equal("", Git(_origin, "for-each-ref", "refs/local-check/"));
    }

    [Fact]
    public void ANamedArchiveThatIsMissing_IsRefused_NotSkipped()
    {
        // Skipping would post "archive gate skipped", which reads as "no mirror here"
        // when the truth is a typo — and on Homelab that verdict cannot ship anyway, so
        // the honest answer is to stop now.
        Known();
        var missing = Path.Combine(_work, "not-mounted");

        var (exit, output) = Check(archive: missing);

        Assert.NotEqual(0, exit);
        Assert.Contains(missing, output);
        Assert.DoesNotContain(Calls(), c => c.StartsWith("dotnet "));
    }

    [Fact]
    public void FewCores_RunsPinnedUnderItsOwnContext_AndNeverTheGates()
    {
        // The canary's two cores find races a 32-core box hides. Its green is not the
        // gate's green — no archive run, a narrower machine — so it must never be
        // readable as local/check by the hook, merge.sh or ship.sh.
        Known();
        Answer("suite", executed: 990);

        var (exit, output) = Check("--few-cores");

        Assert.True(exit == 0, output);
        Assert.Contains(Calls(), c => c.StartsWith("taskset -c 0,1 dotnet test"));
        Assert.DoesNotContain(Calls(), c => c.Contains(GateFilter));
        Assert.Equal(["local/few-cores", "local/few-cores"], Statuses().Select(s => s.Context));
        Assert.Equal("success", Statuses()[^1].State);
    }

    // ---------------------------------------------------------------- pre-push

    [Theory]
    [InlineData("main", null, false)]
    [InlineData("main", "local/check,failure,homelab · tests failed: 2 of 990", false)]
    [InlineData("main", "local/check,pending,homelab · running", false)]
    [InlineData("main", "local/check,success,homelab · 990 tests · archive gate 259", true)]
    // This machine has the mirror, so a verdict from one that did not is not enough.
    [InlineData("main", "local/check,success,devbox · 990 tests · archive gate skipped", false)]
    // The canary's green is under its own context and opens nothing.
    [InlineData("main", "local/few-cores,success,homelab · 990 tests · 2 cores", false)]
    // Deleting main is never a thing a hook should wave through.
    [InlineData(":main", "local/check,success,homelab · 990 tests · archive gate 259", false)]
    // Branches are not gated: they are where work happens, and they get pushed constantly.
    [InlineData("feature", null, true)]
    // The verdict that counts is the pushed commit's, not whatever is checked out.
    [InlineData("main", "local/check,success,homelab · 990 tests · archive gate 259", false, "HEAD~1")]
    public void ThePrePushHook_OpensMainOnlyToAGreenCheck(
        string target, string? status, bool allowed, string pushed = "HEAD")
    {
        Git(_repo, "commit", "-q", "--allow-empty", "-m", "second");
        Git(_repo, "commit", "-q", "--allow-empty", "-m", "third");
        var before = Git(_origin, "rev-parse", "main").Trim();
        var pushedSha = Git(_repo, "rev-parse", pushed).Trim();
        // GitHub keys a status by commit: this one is on HEAD and on nothing else.
        if (status is not null)
        {
            var s = status.Split(',', 3);
            File.WriteAllText(Path.Combine(_stubs, "status", Head + ".json"),
                $$"""{"statuses":[{"context":"{{s[0]}}","state":"{{s[1]}}","description":"{{s[2]}}"}]}""");
        }

        var refspec = target.StartsWith(':') ? target : $"{pushed}:refs/heads/{target}";
        var (exit, output) = Run(_repo, "git",
            ["-c", $"core.hooksPath={Path.Combine(Repository.Root(), ".githooks")}", "push", "-q", "origin", refspec]);

        Assert.True(allowed == (exit == 0), output);
        if (target == "feature")
        {
            Assert.DoesNotContain(Calls(), c => c.StartsWith("gh "));
            return;
        }
        Assert.Equal(allowed ? pushedSha : before, Git(_origin, "rev-parse", "main").Trim());
        if (allowed)
            return;
        // Refused by the hook, not by something else on the way.
        Assert.Contains("pre-push:", output);
        if (target == "main")
        {
            Assert.Contains(pushedSha, output);
            Assert.Contains("scripts/check.sh", output);
        }
    }

    // ---------------------------------------------------------------- setup-hooks

    /// <summary>
    /// The gate has to hold from any checkout of the clone. Claude Code rewrites a relative
    /// <c>core.hooksPath</c> to the main checkout's absolute <c>.githooks</c> whenever it
    /// makes an agent worktree, and that checkout is often on a commit from before the
    /// gate, where git then finds no hook and lets main through. So setup-hooks must leave
    /// git on the clone's own hooks directory, and a tree with no tracked hook must refuse
    /// main rather than skip the check.
    /// </summary>
    [Theory]
    [InlineData(false, "main", null, false, "predates the local gate")]
    [InlineData(false, "feature", null, true, null)]
    [InlineData(true, "main", null, false, "has no local/check")]
    [InlineData(true, "main", "local/check,success,homelab · 990 tests · archive gate 259", true, null)]
    public void SetupHooks_GatesMainFromEveryCheckout(
        bool tracked, string target, string? status, bool allowed, string? refusal)
    {
        if (tracked)
        {
            foreach (var file in new[] { Path.Combine(".githooks", "pre-push"), Path.Combine("scripts", "local-check-lib.sh") })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_repo, file))!);
                File.Copy(Path.Combine(Repository.Root(), file), Path.Combine(_repo, file));
            }
            Git(_repo, "add", ".");
            Git(_repo, "commit", "-q", "-m", "the tracked hook");
        }
        else
        {
            Git(_repo, "commit", "-q", "--allow-empty", "-m", "a commit from before the gate");
        }
        if (status is not null)
        {
            var s = status.Split(',', 3);
            File.WriteAllText(Path.Combine(_stubs, "status", Head + ".json"),
                $$"""{"statuses":[{"context":"{{s[0]}}","state":"{{s[1]}}","description":"{{s[2]}}"}]}""");
        }
        // What the harness leaves behind: an absolute path to a tree with no hook in it.
        Git(_repo, "config", "core.hooksPath", Path.Combine(_work, "elsewhere", ".githooks"));

        var setup = Run(_repo, "bash", [Path.Combine(Repository.Root(), "scripts", "setup-hooks.sh")]);
        Assert.True(setup.Exit == 0, setup.Output);
        var before = Git(_origin, "rev-parse", "main").Trim();
        var (exit, output) = Run(_repo, "git", ["push", "-q", "origin", $"HEAD:refs/heads/{target}"]);

        Assert.True(allowed == (exit == 0), output);
        if (refusal is not null)
        {
            Assert.Contains(refusal, output);
            Assert.Equal(before, Git(_origin, "rev-parse", "main").Trim());
        }
    }

    // ---------------------------------------------------------------- the rig

    /// <summary>Tells the <c>gh</c> stub GitHub has seen every commit.</summary>
    private void Known() => File.WriteAllText(Path.Combine(_stubs, "known"), "");

    /// <summary>
    /// What the <c>dotnet</c> stub reports for one run: a trx with these counts (none at all
    /// when <paramref name="executed"/> is -1) and this exit code (-2: interrupt check.sh).
    /// </summary>
    private void Answer(string run, int executed, int failed = 0, int exit = 0) =>
        File.WriteAllText(Path.Combine(_stubs, run), $"{executed} {failed} {exit}\n");

    private (int Exit, string Output) Check(string? argument = null, string? archive = null) =>
        Run(_repo, "bash",
            [Path.Combine(Repository.Root(), "scripts", "check.sh"), .. argument is null ? Array.Empty<string>() : [argument]],
            archive ?? _archive);

    private string[] Calls() => File.Exists(CallsLog) ? File.ReadAllLines(CallsLog) : [];

    private (string State, string Context, string Description)[] Statuses() =>
        [.. Calls()
            .Where(c => c.Contains("/statuses/"))
            .Select(c => (Field(c, "state"), Field(c, "context"), Field(c, "description")))];

    /// <summary>The stub logs each <c>-f key=value</c> as a tab-separated field.</summary>
    private static string Field(string call, string key) =>
        call.Split('\t').Single(part => part.StartsWith(key + "=")).Substring(key.Length + 1);

    private (int Exit, string Output) Run(string directory, string file, string[] arguments, string? archive = null)
    {
        var start = new ProcessStartInfo(file, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            WorkingDirectory = directory,
        };
        start.Environment["PATH"] = _stubs + ":" + Environment.GetEnvironmentVariable("PATH");
        start.Environment["GIT_CONFIG_GLOBAL"] = _gitConfig;
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["STUB_DIR"] = _stubs;
        start.Environment["STUB_CALLS"] = CallsLog;
        start.Environment["STUB_ORIGIN"] = _origin;
        start.Environment["WPBL_ARCHIVE_DIR"] = archive ?? _archive;

        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var stderr = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd() + stderr.Result;
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private string Git(string directory, params string[] arguments)
    {
        var (exit, output) = Run(directory, "git", arguments);
        Assert.True(exit == 0, $"git {string.Join(' ', arguments)}: {output}");
        return output;
    }

    private void WriteStubs()
    {
        // gh: the three calls the gate makes. A status read is answered from
        // status/<sha>.json (no statuses when that commit has none) through the caller's
        // own --jq, so the lib's filter is what picks the context. A POST of the state named
        // in refuse-post fails, as GitHub's answer to it would.
        Stub("gh", """
            if [ "$1 $2" = "api -X" ]; then
                sha="${4##*/}"
                line="gh api -X $3 $4"
                shift 4
                while [ $# -gt 0 ]; do line="$line	$2"; shift 2; done
                if git --git-dir="$STUB_ORIGIN" rev-parse -q --verify "refs/local-check/$sha" >/dev/null; then
                    line="$line	ref=present"
                else
                    line="$line	ref=absent"
                fi
                printf '%s\n' "$line" >> "$STUB_CALLS"
                if [ -f "$STUB_DIR/refuse-post" ] && [[ "$line" == *"	state=$(cat "$STUB_DIR/refuse-post")	"* ]]; then
                    echo '{"message":"Server Error"}'
                    exit 1
                fi
                echo '{}'
                exit 0
            fi
            printf 'gh %s\n' "$*" >> "$STUB_CALLS"
            case "$2" in
                */status)
                    sha="${2%/status}"; sha="${sha##*/}"
                    if [ -f "$STUB_DIR/status/$sha.json" ]; then
                        jq -r "$4" "$STUB_DIR/status/$sha.json"
                    else
                        jq -r "$4" <<<'{"statuses":[]}'
                    fi ;;
                *)
                    [ -f "$STUB_DIR/known" ] || { echo '{"message":"No commit found for SHA"}'; exit 1; }
                    echo '{}' ;;
            esac
            """);

        // dotnet: writes the trx a run would, with the counts the test answered.
        Stub("dotnet", """
            printf 'dotnet %s archive=%s\n' "$*" "${WPBL_ARCHIVE_DIR-unset}" >> "$STUB_CALLS"
            run=suite; dir=; log=
            while [ $# -gt 0 ]; do
                case "$1" in
                    --filter) run=gate ;;
                    --results-directory) dir="$2" ;;
                    --logger) log="${2#*LogFileName=}" ;;
                esac
                shift
            done
            read -r executed failed code < "$STUB_DIR/$run"
            if [ "$code" = -2 ]; then kill -INT "$PPID"; code=1; fi
            if [ "$executed" -ge 0 ]; then
                mkdir -p "$dir"
                printf '<TestRun><ResultSummary><Counters total="%s" executed="%s" passed="%s" failed="%s" /></ResultSummary></TestRun>\n' \
                    "$executed" "$executed" "$((executed - failed))" "$failed" > "$dir/$log"
            fi
            exit "$code"
            """);

        Stub("taskset", """
            printf 'taskset %s\n' "$*" >> "$STUB_CALLS"
            shift 2
            exec "$@"
            """);
    }

    private void Stub(string name, string body)
    {
        var path = Path.Combine(_stubs, name);
        File.WriteAllText(path, "#!/usr/bin/env bash\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
