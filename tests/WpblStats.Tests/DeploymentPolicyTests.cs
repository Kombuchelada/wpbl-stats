using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The two guarantees the droplet's stack files exist to make, asserted on the files
/// themselves. Both are invisible at runtime until the day they are broken, and the day
/// they are broken is a game day: a web deploy that can reach capture takes the
/// irreplaceable half of the pipeline down with it (ADR-0003, issue #45).
/// </summary>
public sealed class DeploymentPolicyTests
{
    private static readonly string Deploy = Path.Combine(Repository.Root(), "deploy");

    [Fact]
    public void TheWebStack_HasNoWayToNameCapture()
    {
        // Not "capture is behind a profile" — a flag someone can pass. A deploy runs
        // `docker compose -f docker-compose.prod.yml`, and what that command cannot do
        // is act on a service the file does not define.
        Assert.DoesNotContain("capture", Services("docker-compose.prod.yml"));
    }

    [Fact]
    public void CaptureRuns_InAComposeProjectOfItsOwn()
    {
        // The same argument one level up: `--remove-orphans` and `down` act on a
        // project, so capture belongs to a different one. Sharing a name would put it
        // back inside the blast radius of a web deploy however separate its file is.
        var web = ProjectName("docker-compose.prod.yml");
        var capture = ProjectName("docker-compose.capture.yml");

        Assert.NotEqual("", web);
        Assert.NotEqual("", capture);
        Assert.NotEqual(web, capture);
    }

    [Fact]
    public void Capture_PublishesNoPort()
    {
        // Caddy is the only container on the box with a published port (ADR-0002), and
        // capture serves nothing at all — it has no listening side to expose.
        Assert.DoesNotContain("ports:", File.ReadAllText(Path.Combine(Deploy, "docker-compose.capture.yml")));
    }

    [Fact]
    public void CaptureDeploy_TagsTheImageWithAnExpandedSha_NotTheArgumentAsTyped()
    {
        // scripts/ship.sh tags images with the full sha, while `git rev-parse --verify`
        // resolves an abbreviated one without complaint. Interpolating the argument
        // straight into the tag therefore builds a script that validates a short sha,
        // materialises its stack file, and only then fails at the pull — halfway
        // through a deliberate act taken at an hour with no game on.
        var script = File.ReadAllText(Path.Combine(Deploy, "capture.sh"));

        Assert.Contains("FULL_SHA=\"$(git_repo rev-parse", script);
        Assert.Contains("WPBL_CAPTURE_IMAGE=\"$IMAGE_REPO:sha-$FULL_SHA\"", script);
        Assert.DoesNotContain("sha-$SHA", script);
    }

    /// <summary>
    /// The admin listener (#119) is a second Kestrel binding that Caddy does not proxy and
    /// the internet cannot reach. Both halves are properties of this file and of nothing at
    /// runtime: a wildcard publish or a reverse_proxy pointed one port along would put the
    /// site's own freshness scheme on the public site, and the site would look identical.
    /// </summary>
    [Fact]
    public void TheAdminListener_IsBoundOnLoopbackAndNeverProxied()
    {
        var stack = File.ReadAllText(Path.Combine(Deploy, "docker-compose.prod.yml"));
        var caddyfile = File.ReadAllText(Path.Combine(Deploy, "Caddyfile"));

        // Site first, admin second: ASPNETCORE_URLS' order is not cosmetic to a reader who
        // assumes the first one is the one Caddy talks to.
        Assert.Contains("ASPNETCORE_URLS: http://0.0.0.0:8080;http://0.0.0.0:8081", stack);
        Assert.Contains("- \"127.0.0.1:8081:8081\"", stack);
        Assert.DoesNotContain("- \"8081:8081\"", stack);

        // Caddy reaches web on the site's port only. Every reverse_proxy in the file, so a
        // site block added later cannot quietly be the exception.
        // Directive lines, not the prose: the file's comments name `reverse_proxy` while
        // explaining what it does, and a test that read those as configuration would be
        // asserting against an explanation.
        var proxied = Regex.Matches(caddyfile, @"^\s*reverse_proxy\s+(\S+)", RegexOptions.Multiline)
            .Select(match => match.Groups[1].Value);
        Assert.NotEmpty(proxied);
        Assert.All(proxied, upstream => Assert.Equal("web:8080", upstream));
    }

    /// <summary>The service names a stack file defines, ignoring the prose around them.</summary>
    private static IReadOnlyList<string> Services(string file)
    {
        var text = File.ReadAllText(Path.Combine(Deploy, file));
        var services = text[(text.IndexOf("\nservices:", StringComparison.Ordinal) + 1)..];
        return [.. Regex.Matches(services, @"^  ([a-z][a-z0-9-]*):$", RegexOptions.Multiline)
            .Select(match => match.Groups[1].Value)];
    }

    private static string ProjectName(string file) =>
        Regex.Match(File.ReadAllText(Path.Combine(Deploy, file)), @"^name:\s*(\S+)$", RegexOptions.Multiline)
            .Groups[1].Value;
}
