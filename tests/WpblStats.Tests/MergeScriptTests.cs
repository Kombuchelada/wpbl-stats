using System.Diagnostics;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// <c>scripts/merge.sh</c> — the only way onto <c>main</c> since CI left GitHub (#243, #247).
/// It merges pull requests locally, in GitHub's own merge-commit shape, runs
/// <c>scripts/check.sh</c> on every merge commit, and only then pushes; GitHub marks each PR
/// merged when its commits land in its base.
///
/// <para>
/// The contract is twofold. A stack lands in order, each PR as its own gated merge commit,
/// and a stacked PR is retargeted to the base <i>before</i> the push, or GitHub never sees
/// it merged. And when anything is wrong — a PR that is not open, a base that is not the
/// stack's, a conflict, a red check — nothing lands and nothing is retargeted.
/// </para>
///
/// <para>
/// The script runs for real against a throwaway repository with a bare <c>origin</c>, whose
/// <c>post-receive</c> hook logs each push. The repository carries copies of the real
/// <c>check.sh</c> and its lib, because merge.sh runs the gate from the merged tree; so the
/// gate here is the real one, and only what it talks to is stubbed: <c>gh</c> (pull requests
/// from canned JSON, every commit known, statuses logged) and <c>dotnet</c> (a trx with the
/// counts it is told). Every stub and the hook append to one calls log, in order.
/// </para>
/// </summary>
public sealed class MergeScriptTests : IDisposable
{
    private readonly string _work;
    private readonly string _origin;
    private readonly string _upstream;
    private readonly string _repo;
    private readonly string _stubs;
    private readonly string _archive;
    private readonly string _gitConfig;
    private readonly string _a;
    private readonly string _b;

    public MergeScriptTests()
    {
        _work = Directory.CreateTempSubdirectory("merge").FullName;
        _origin = Path.Combine(_work, "origin.git");
        _upstream = Path.Combine(_work, "upstream");
        _repo = Path.Combine(_work, "repo");
        _stubs = Path.Combine(_work, "stubs");
        _archive = Path.Combine(_work, "archive");
        _gitConfig = Path.Combine(_work, "gitconfig");
        Directory.CreateDirectory(_stubs);
        Directory.CreateDirectory(_archive);
        File.WriteAllText(_gitConfig, "[user]\n\tname = Test\n\temail = test@example.invalid\n");

        Git(_work, "init", "-q", "--bare", "-b", "main", _origin);
        Hook(Path.Combine(_origin, "hooks", "post-receive"), $$"""
            while read -r _ new ref; do printf 'push %s %s\n' "$ref" "$new" >> '{{CallsLog}}'; done
            """);

        Git(_work, "clone", "-q", _origin, _upstream);
        Directory.CreateDirectory(Path.Combine(_upstream, "scripts"));
        foreach (var script in new[] { "check.sh", "local-check-lib.sh" })
            File.Copy(Path.Combine(Repository.Root(), "scripts", script), Path.Combine(_upstream, "scripts", script));
        File.WriteAllText(Path.Combine(_upstream, "README"), "a repository\n");
        Git(_upstream, "add", ".");
        Git(_upstream, "commit", "-q", "-m", "first");
        Git(_upstream, "push", "-q", "origin", "HEAD:main");

        // PR #11 is branch a, onto main; PR #12 is branch b, stacked on a.
        _a = Branch("a", from: "main", file: "a.txt", content: "from a\n");
        _b = Branch("b", from: "a", file: "b.txt", content: "from b\n");
        Pr(11, "OPEN", "main", "a", _a, "Add a");
        Pr(12, "OPEN", "a", "b", _b, "Add b, on top of a");

        Git(_work, "clone", "-q", _origin, _repo);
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

    [Fact]
    public void AStackLandsInOrder_EachMergeChecked_AndTheStackedPrRetargetedBeforeThePush()
    {
        // Whatever the person running it has on their checkout stays theirs: the merging
        // happens in a worktree of its own.
        Git(_repo, "switch", "-q", "-c", "my-work");
        File.WriteAllText(Path.Combine(_repo, "README"), "an edit nobody committed\n");

        var (exit, output) = Merge("11", "12");

        Assert.True(exit == 0, output);
        var main = Git(_origin, "rev-parse", "main").Trim();
        var firstParents = Git(_origin, "log", "--first-parent", "--format=%H", "main").Trim().Split('\n');
        Assert.Equal(3, firstParents.Length);
        var (mergeB, mergeA) = (firstParents[0], firstParents[1]);
        Assert.Equal(main, mergeB);

        // Two merge commits, A then B, each with GitHub's message and the PR's head as its
        // second parent — which is how GitHub recognises both as merged.
        Assert.Equal("Merge pull request #11 from someone/a\n\nAdd a", Message(mergeA));
        Assert.Equal(_a, Git(_origin, "rev-parse", mergeA + "^2").Trim());
        Assert.Equal("Merge pull request #12 from someone/b\n\nAdd b, on top of a", Message(mergeB));
        Assert.Equal(_b, Git(_origin, "rev-parse", mergeB + "^2").Trim());

        // check.sh passed on each merge commit, not only on the tip.
        var calls = Calls();
        foreach (var merge in new[] { mergeA, mergeB })
            Assert.Contains(calls, c => c.Contains($"/statuses/{merge} ") && c.Contains("state=success"));

        // B is based on a, which is never pushed to: unless it is retargeted to main first,
        // its commits land somewhere GitHub is not looking and it stays open. A is not touched.
        var retarget = Array.IndexOf(calls, "gh pr edit 12 --base main");
        var push = Array.IndexOf(calls, $"push refs/heads/main {main}");
        Assert.True(retarget >= 0 && push > retarget, string.Join('\n', calls));
        Assert.Single(calls, c => c.StartsWith("gh pr edit"));

        Assert.Equal("my-work", Git(_repo, "branch", "--show-current").Trim());
        Assert.Equal("an edit nobody committed\n", File.ReadAllText(Path.Combine(_repo, "README")));
        Assert.Single(Git(_repo, "worktree", "list").Trim().Split('\n'));
    }

    [Theory]
    [InlineData("not open", "is MERGED, not open")]
    // Its base is some branch this run is not landing: merging it here would land it on the
    // wrong branch, and GitHub would not mark it merged anyway.
    [InlineData("unrelated base", "neither 'main' nor the head branch")]
    // The stack given upside down: B before the A it is based on.
    [InlineData("out of order", "neither 'main' nor the head branch")]
    [InlineData("conflict", "does not merge cleanly")]
    [InlineData("red check", "check.sh failed on the merge of #11")]
    [InlineData("dry run", "dry run")]
    public void WhenItMustNotLand_NothingIsPushedOrRetargeted(string case_, string reason)
    {
        var order = new[] { "11", "12" };
        switch (case_)
        {
            case "not open":
                Pr(12, "MERGED", "a", "b", _b, "Add b, on top of a");
                break;
            case "unrelated base":
                Pr(12, "OPEN", "elsewhere", "b", _b, "Add b, on top of a");
                break;
            case "out of order":
                order = ["12", "11"];
                break;
            case "conflict":
                var clash = Branch("clash", from: "main", file: "a.txt", content: "not what a says\n");
                Pr(12, "OPEN", "main", "clash", clash, "Add a, differently");
                break;
            case "red check":
                File.WriteAllText(Path.Combine(_stubs, "failing"), "");
                break;
            case "dry run":
                order = ["--dry-run", .. order];
                break;
        }
        var before = Git(_origin, "rev-parse", "main").Trim();

        var (exit, output) = Merge(order);

        Assert.True((case_ == "dry run") == (exit == 0), output);
        Assert.Contains(reason, output);
        Assert.Equal(before, Git(_origin, "rev-parse", "main").Trim());
        Assert.DoesNotContain(Calls(), c => c.StartsWith("gh pr edit") || c.StartsWith("push refs/heads/"));
        Assert.Single(Git(_repo, "worktree", "list").Trim().Split('\n'));
    }

    // ---------------------------------------------------------------- the rig

    /// <summary>Pushes a branch of one commit on top of <paramref name="from"/>; returns its sha.</summary>
    private string Branch(string name, string from, string file, string content)
    {
        Git(_upstream, "switch", "-q", "-c", name, "origin/" + from);
        File.WriteAllText(Path.Combine(_upstream, file), content);
        Git(_upstream, "add", file);
        Git(_upstream, "commit", "-q", "-m", "on " + name);
        Git(_upstream, "push", "-q", "origin", "HEAD:" + name);
        Git(_upstream, "fetch", "-q");
        return Git(_upstream, "rev-parse", "HEAD").Trim();
    }

    /// <summary>What <c>gh pr view</c> answers for PR <paramref name="number"/>.</summary>
    private void Pr(int number, string state, string baseRef, string head, string oid, string title) =>
        File.WriteAllText(Path.Combine(_stubs, $"pr-{number}.json"), $$"""
            {"number":{{number}},"state":"{{state}}","title":"{{title}}",
             "url":"https://github.com/someone/repo/pull/{{number}}",
             "baseRefName":"{{baseRef}}","headRefName":"{{head}}","headRefOid":"{{oid}}",
             "headRepositoryOwner":{"login":"someone"} }
            """);

    private string Message(string sha) => Git(_origin, "log", "-1", "--format=%B", sha).Trim();

    private string[] Calls() => File.Exists(CallsLog) ? File.ReadAllLines(CallsLog) : [];

    private (int Exit, string Output) Merge(params string[] arguments)
    {
        // The rig's own pushes are not the script's.
        File.Delete(CallsLog);
        return Run(_repo, "bash", [Path.Combine(Repository.Root(), "scripts", "merge.sh"), .. arguments]);
    }

    private (int Exit, string Output) Run(string directory, string file, string[] arguments)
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
        start.Environment["WPBL_ARCHIVE_DIR"] = _archive;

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
        // gh: pull requests from the canned JSON through the caller's own --jq; every commit
        // is one GitHub has seen; a status post is logged with its fields.
        Hook(Path.Combine(_stubs, "gh"), """
            printf 'gh %s\n' "$*" >> "$STUB_CALLS"
            if [ "$1 $2" = "pr view" ]; then
                pr="$3"
                while [ "$1" != --jq ]; do shift; done
                exec jq -r "$2" "$STUB_DIR/pr-$pr.json"
            fi
            echo '{}'
            """);

        // dotnet: the trx a green run writes, or a red one once the test says so.
        Hook(Path.Combine(_stubs, "dotnet"), """
            dir=; log=
            while [ $# -gt 0 ]; do
                case "$1" in
                    --results-directory) dir="$2" ;;
                    --logger) log="${2#*LogFileName=}" ;;
                esac
                shift
            done
            failed=0
            [ ! -f "$STUB_DIR/failing" ] || failed=1
            mkdir -p "$dir"
            printf '<TestRun><ResultSummary><Counters total="5" executed="5" passed="%s" failed="%s" /></ResultSummary></TestRun>\n' \
                "$((5 - failed))" "$failed" > "$dir/$log"
            exit "$failed"
            """);
    }

    private static void Hook(string path, string body)
    {
        File.WriteAllText(path, "#!/usr/bin/env bash\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
