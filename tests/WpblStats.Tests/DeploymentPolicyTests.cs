using System.Text.RegularExpressions;

namespace WpblStats.Tests;

/// <summary>
/// The two guarantees the droplet's stack files exist to make, asserted on the files
/// themselves. Both are invisible at runtime until the day they are broken, and the day
/// they are broken is a game day: a web deploy that can reach capture takes the
/// irreplaceable half of the pipeline down with it (ADR-0003, issue #45).
/// </summary>
public sealed class DeploymentPolicyTests
{
    private static readonly string Deploy = Path.Combine(RepositoryRoot(), "deploy");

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
        // CI tags images with the full `github.sha`, while `git rev-parse --verify`
        // resolves an abbreviated one without complaint. Interpolating the argument
        // straight into the tag therefore builds a script that validates a short sha,
        // materialises its stack file, and only then fails at the pull — halfway
        // through a deliberate act taken at an hour with no game on.
        var script = File.ReadAllText(Path.Combine(Deploy, "capture.sh"));

        Assert.Contains("FULL_SHA=\"$(git_repo rev-parse", script);
        Assert.Contains("WPBL_CAPTURE_IMAGE=\"$IMAGE_REPO:sha-$FULL_SHA\"", script);
        Assert.DoesNotContain("sha-$SHA", script);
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

    /// <summary>The checkout these tests are running out of, found by the solution file.</summary>
    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "WpblStats.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("no repository root above " + AppContext.BaseDirectory);
    }
}
