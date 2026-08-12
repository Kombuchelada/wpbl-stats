using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The invariants that keep CI runnable when Homelab is not. A self-hosted runner is a
/// machine in a house, and the failure it introduces is silent: a job that names an
/// offline runner queues forever rather than failing, so nothing reports and nothing
/// deploys (issue #51). Every one of these is a property of the workflow files, invisible
/// until the day the box is off.
/// </summary>
public sealed class CiPolicyTests
{
    private static readonly string Workflows = Path.Combine(Repository.Root(), ".github", "workflows");

    private static string Ci() => File.ReadAllText(Path.Combine(Workflows, "ci.yml"));

    private static string Canary() => File.ReadAllText(Path.Combine(Workflows, "canary.yml"));

    private static string PickAction() =>
        File.ReadAllText(Path.Combine(Repository.Root(), ".github", "actions", "pick-runner", "action.yml"));

    [Fact]
    public void NoJob_NamesTheSelfHostedRunnerDirectly()
    {
        // The whole fallback rests on this. `runs-on` is evaluated before a runner is
        // looked for, so a job spelling `[self-hosted, homelab]` inline cannot reroute —
        // it waits, past any `timeout-minutes`, because queue time is not run time.
        var targets = Regex.Matches(Ci(), @"^\s*runs-on:\s*(\S.*)$", RegexOptions.Multiline)
            .Select(match => match.Groups[1].Value.Trim());

        Assert.All(targets, target =>
            Assert.True(
                target is "ubuntu-latest"
                    or "${{ fromJSON(needs.pick.outputs.labels) }}"
                    or "${{ fromJSON(needs.repick.outputs.labels) }}",
                $"runs-on: {target} — every runner choice must come from a probe job, or be hosted outright"));
    }

    [Fact]
    public void TheProbe_ChoosesHosted_WhenItCannotGetAnAnswer()
    {
        // Fail toward the path that needs nothing local: an API error, an expired probe
        // token, a missing secret all have to land on `ubuntu-latest`, because the
        // alternative is dispatching to a runner nobody has confirmed is alive.
        var probe = PickAction();

        Assert.Contains("|| online=0", probe);
        Assert.Contains("host=hosted", probe);
        Assert.Contains("labels='[\"ubuntu-latest\"]'", probe);
    }

    [Fact]
    public void TheDeploy_AsksAgain_AfterTheBuildItWaitedOn()
    {
        // The window this closes is minutes wide and its failure is silent: Homelab
        // passes the probe at the top of the run, is off by the time `publish` finishes,
        // and the deploy queues for a runner nobody is listening on — with the images
        // already pushed, so the registry says the commit shipped while the droplet
        // serves the old one.
        var deploy = Regex.Match(Ci(), @"^  deploy:\n(?<body>(?:    .*\n|\n)+)", RegexOptions.Multiline);

        Assert.True(deploy.Success, "ci.yml no longer has a job called 'deploy'");
        Assert.Contains("needs.repick.outputs.labels", deploy.Groups["body"].Value);
        Assert.DoesNotContain("needs.pick.outputs", deploy.Groups["body"].Value);
    }

    [Fact]
    public void TheFullArchiveSuite_RunsOnlyWhenHomelabWasPicked()
    {
        // It reads the nightly bucket mirror off Homelab's disk (#18). On a hosted runner
        // that path does not exist, and the job must skip rather than fail the run.
        Assert.Contains("if: needs.pick.outputs.host == 'homelab'", Ci());
    }

    [Fact]
    public void TheFullArchiveSuite_GatesTheDeploy_WithoutBlockingTheHostedPath()
    {
        // A red release gate that ships anyway is a notification, not a gate — and the
        // gate this one is is a parser regression the committed fixtures cannot see. It
        // has to hold on the days it runs and let the run through on the days it does
        // not, which is what the difference between `!= 'failure'` and `== 'success'`
        // buys: a skipped job is neither.
        var ci = Ci();

        Assert.Contains("needs: [test, reconcile-archive]", ci);
        Assert.Contains("needs.reconcile-archive.result != 'failure'", ci);
        Assert.Contains("!cancelled()", ci);
    }

    [Fact]
    public void TheDeploy_JoinsTheTailnet_OnlyFromAHostedRunner()
    {
        // Homelab is already a tailnet node. The action's tailscaled would fight the
        // host's daemon over the same state, so on that path the join is skipped and the
        // droplet is reached over the tailnet the box is already on.
        var join = Regex.Match(
            Ci(),
            @"^      - name: Join the tailnet\n(?<body>(?:        .*\n|\n)+)",
            RegexOptions.Multiline);

        Assert.True(join.Success, "the deploy job no longer has a step named 'Join the tailnet'");
        Assert.Contains("if: needs.repick.outputs.host != 'homelab'", join.Groups["body"].Value);
    }

    [Fact]
    public void TheTwoJobsOnTheBox_WaitOnTheProbeAndNothingElse()
    {
        // `test` and `reconcile-archive` are the pair the second runner service exists to
        // overlap (#91): same box, no dependency between them. A `needs` from one to the
        // other would serialise them again, and the symptom would be a run that is merely
        // slower — nothing red, nothing to notice.
        var ci = Ci();

        foreach (var job in new[] { "test", "reconcile-archive" })
        {
            var body = Regex.Match(ci, $@"^  {job}:\n(?<body>(?:    .*\n|\n)+)", RegexOptions.Multiline);

            Assert.True(body.Success, $"ci.yml no longer has a job called '{job}'");
            Assert.Contains("needs: pick", body.Groups["body"].Value);
        }
    }

    [Fact]
    public void TheBox_ListensWithMoreThanOneRunner()
    {
        // One runner service executes one job at a time, so a single listener made the
        // pair above queue behind each other — ~26s of a ~218s run, measured on run
        // 31636823599. Capacity is the count; what makes the capacity reachable is that
        // every instance carries the *same* label, because the probe asks for a label and
        // not for a machine. Differentiate them and the second one idles.
        var script = File.ReadAllText(Path.Combine(Repository.Root(), "scripts", "homelab-runner.sh"));

        var count = Regex.Match(script, @"RUNNER_COUNT=""\$\{WPBL_RUNNER_COUNT:-(?<n>\d+)\}""");
        Assert.True(count.Success, "homelab-runner.sh no longer has a default runner count");
        Assert.True(
            int.Parse(count.Groups["n"].Value) >= 2,
            "the default runner count is back to one, and CI's jobs serialise again");

        Assert.Contains("--labels \"$RUNNER_LABELS\"", script);
        Assert.Contains("--name \"$name\"", script);
    }

    [Fact]
    public void TheFewCoreCanary_StaysOnAHostedRunner()
    {
        // Two-core hosted iron is what exposed the harness race fixed in d2235dd, a test
        // that had passed on this 32-core box every time for a day. Homelab hides that
        // class of bug, so a scheduled run stays on the small runner — which also keeps
        // the fallback path exercised, so it cannot rot unnoticed.
        var canary = Canary();

        Assert.Contains("schedule:", canary);
        Assert.DoesNotContain("self-hosted", canary);
        Assert.DoesNotContain("needs.pick", canary);
        Assert.All(
            Regex.Matches(canary, @"^\s*runs-on:\s*(\S.*)$", RegexOptions.Multiline)
                .Select(match => match.Groups[1].Value.Trim()),
            target => Assert.Equal("ubuntu-latest", target));
    }
}
