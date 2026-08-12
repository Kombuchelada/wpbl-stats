using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The properties of <c>scripts/dev-site.sh</c> that are invisible until the day they
/// cost something. It is a convenience script, run half-attended on a laptop, and every
/// guarantee below is one a reader would assume rather than check (issue #90).
/// </summary>
public sealed class DevStackPolicyTests
{
    private static string DevSite() =>
        File.ReadAllText(Path.Combine(Repository.Root(), "scripts", "dev-site.sh"));

    /// <summary>
    /// The script with its comments removed. Every assertion below is about what the
    /// script <em>does</em>, and the header comments name the traps deliberately — a
    /// test that read those as calls would forbid explaining the thing it forbids.
    /// </summary>
    private static string DevSiteCommands() =>
        string.Join('\n', DevSite().Split('\n').Where(line => !line.TrimStart().StartsWith('#')));

    [Fact]
    public void Teardown_TurnsOffOnePort_RatherThanResettingTheServeConfig()
    {
        // `tailscale serve reset` is the obvious way to undo a serve and it is the wrong
        // one: the config is the machine's, not this project's. On Homelab the root
        // serve already proxies an unrelated homepage, so a reset here takes that down
        // with it — and nothing about this script's own output would say so.
        var script = DevSiteCommands();

        Assert.DoesNotContain("serve reset", script);
        Assert.Contains("serve --https=\"$SERVE_PORT\" off", script);
    }

    [Fact]
    public void Teardown_KeepsTheDatabaseVolume()
    {
        // `docker compose down -v` is muscle memory and here it is self-defeating: the
        // pgdata volume is the whole point of the seed, so taking it costs the twenty
        // thousand snapshots this script exists to stop replaying. Stopping is cheap;
        // starting again is not.
        var down = Regex.Matches(DevSiteCommands(), @"^\s*(?:docker\s+)?compose.*\bdown\b.*$", RegexOptions.Multiline)
            .Select(match => match.Value);

        Assert.NotEmpty(down);
        Assert.All(down, line =>
        {
            Assert.DoesNotContain("-v", line);
            Assert.DoesNotContain("--volumes", line);
        });
    }

    [Fact]
    public void TheSeed_IsReadBackBeforeItBecomesTheSeed()
    {
        // A dump that dies halfway still writes a file, and nobody finds out until the
        // restore — the same lesson scripts/pg-backup.sh is built around. So the dump
        // lands beside the seed, pg_restore reads its table of contents back, and only a
        // dump that parses is moved into place. An interrupted `save` therefore leaves
        // the previous good seed rather than a plausible-looking stub.
        var script = DevSiteCommands();

        Assert.Contains("pg_restore --list", script);
        Assert.Contains("$SEED.part", script);
        Assert.Contains("mv \"$SEED.part\" \"$SEED\"", script);
    }

    [Fact]
    public void TheSeed_ReachesPgRestoreAsAFile_NeverOnStandardInput()
    {
        // `pg_restore ... < "$SEED"` is the shape that reads correctly and is wrong here:
        // a custom-format archive redirected into `compose exec` does not arrive intact,
        // and pg_restore reports "did not find magic string in file header" — which reads
        // as a corrupt dump rather than as a corrupt delivery, and sends the reader to
        // re-dump a database that was fine. The seed is copied into the container and
        // named as a path instead.
        var script = DevSiteCommands();

        Assert.DoesNotContain("< \"$SEED\"", script);
        Assert.DoesNotContain("< \"$SEED.part\"", script);
        Assert.Contains("compose cp", script);
    }

    [Fact]
    public void TheSeed_IsOnlyRestoredIntoAnEmptyDatabase()
    {
        // `up` is the command that gets typed without reading it, so the restore has to
        // be the one that cannot overwrite anything. A database with tables in it is a
        // database someone has been using — possibly one that has ingested further than
        // the seed did — and the right move there is to leave it alone and let ingest
        // top it up. Hence a guard, and hence no pg_restore flag that drops first.
        var script = DevSiteCommands();

        Assert.Contains("database_is_empty", script);
        Assert.DoesNotContain("dropdb", script);
        Assert.All(
            Regex.Matches(script, @"^.*\bpg_restore\b.*$", RegexOptions.Multiline).Select(match => match.Value),
            line =>
            {
                Assert.DoesNotContain("--clean", line);
                Assert.DoesNotContain("--create", line);
            });
    }

    [Fact]
    public void NothingIsPipedIntoAQuietGrep()
    {
        // The trap scripts/pg-backup.sh is already written around: under `pipefail` a
        // `grep -q` exits on its first match, the writer upstream dies of SIGPIPE, and
        // the pipeline reports failure — so the check reads "postgres is not running"
        // at exactly the moment postgres is running. Read the output into a variable
        // and match it there.
        var script = DevSiteCommands();

        Assert.DoesNotContain("| grep -q", script);
        Assert.DoesNotContain("|grep -q", script);
    }

    [Fact]
    public void TheSeed_IsNotCommittable()
    {
        // It is a binary snapshot of derived data, sitting in the repo root where `git
        // add -A` will find it. Everything in it can be rebuilt from the Archive, which
        // is exactly why it is not worth a single byte in git history — and history is
        // the one place a large file cannot be taken back out of.
        var ignored = File.ReadAllText(Path.Combine(Repository.Root(), ".gitignore"));

        Assert.Contains("dev-seed.dump", ignored);
    }

    [Fact]
    public void EveryComposeCall_NamesThisRepositorysDevStack_AndNothingUnderDeploy()
    {
        // The droplet has a checkout of this repo too, and it is running the site. A
        // `docker compose down` with no `-f` acts on whatever the working directory
        // implies, so pinning the file at one helper is what stops a script called
        // "dev" from being able to stop production (ADR-0002).
        var script = DevSiteCommands();

        Assert.Contains("compose() { docker compose -f \"$REPO_ROOT/docker-compose.yml\"", script);
        Assert.DoesNotContain("deploy/", script);
        Assert.Single(Regex.Matches(script, @"\bdocker\s+compose\b"));
    }
}
