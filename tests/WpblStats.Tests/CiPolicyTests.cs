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
                target is "ubuntu-latest" or "${{ fromJSON(needs.pick.outputs.labels) }}",
                $"runs-on: {target} — every runner choice must come from the pick job, or be hosted outright"));
    }

    [Fact]
    public void TheProbe_ChoosesHosted_WhenItCannotGetAnAnswer()
    {
        // Fail toward the path that needs nothing local: an API error, an expired probe
        // token, a missing secret all have to land on `ubuntu-latest`, because the
        // alternative is dispatching to a runner nobody has confirmed is alive.
        var ci = Ci();

        Assert.Contains("|| online=0", ci);
        Assert.Contains("host=hosted", ci);
        Assert.Contains("labels='[\"ubuntu-latest\"]'", ci);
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
        Assert.Contains("if: needs.pick.outputs.host != 'homelab'", join.Groups["body"].Value);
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
