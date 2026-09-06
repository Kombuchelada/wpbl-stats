using System.Diagnostics;
using System.Globalization;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// <c>scripts/vault-push.sh</c> — the nightly copy of everything Homelab-only to the Vault
/// (issue #114, <c>docs/adr/0009-homelab-only-data-leaves-homelab-encrypted.md</c>).
///
/// <para>
/// This is the only copy the site's traffic history and the frozen capture tree have off
/// the machine they live on, and everything that could go wrong with it is quiet: bytes
/// that left unencrypted, a copy nobody read back, a verification that covered nothing and
/// pinged green anyway. So the script is run for real — real <c>rclone</c>, a real
/// <c>crypt</c> remote, a real <see cref="FakeHealthchecks"/> — with <c>VAULT_BACKEND</c>
/// pointed at a directory instead of Backblaze. Everything above that swap is production's
/// code path, including the encryption.
/// </para>
/// </summary>
public sealed class VaultPushTests : IAsyncLifetime
{
    /// <summary>
    /// A line from the origin access log, which is what makes the Vault encrypted rather
    /// than merely off-site: the address in it is the reason ANALYTICS.md closes the Spaces
    /// bucket to this file. If a test can find this string in the destination, so can the
    /// storage provider.
    /// </summary>
    private const string Plaintext = """{"ts":1756000000,"request":{"headers":{"Cf-Connecting-Ip":["203.0.113.44"]}}}""";

    private FakeHealthchecks _healthchecks = null!;
    private string _work = null!;
    private string _source = null!;
    private string _bucket = null!;

    public async Task InitializeAsync()
    {
        _healthchecks = await FakeHealthchecks.StartAsync();
        _work = Directory.CreateTempSubdirectory("vault-push").FullName;
        _source = Path.Combine(_work, "wpbl-only");
        _bucket = Path.Combine(_work, "b2");
        Directory.CreateDirectory(Path.Combine(_source, "wpbl-access"));
        Directory.CreateDirectory(_bucket);

        Write(Path.Combine("wpbl-access", "access.log"), Plaintext);
        Write(Path.Combine("wpbl-access", "access.log.2026-08-30.gz"), "rolled");
        Write("frozen-capture-marker.txt", "the witness to the recorded gap");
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

    /// <summary>
    /// Writes a file into the source, backdated an hour. The script verifies only what was
    /// there when the run began — the same promise <c>archive-pull.sh</c> makes, because
    /// the log is still being written while the push runs — so a file stamped "now" is
    /// legitimately out of scope and would make every assertion below vacuous.
    /// </summary>
    private void Write(string relative, string contents)
    {
        var path = Path.Combine(_source, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
    }

    private (int Exit, string Output) Push(bool dryRun = false, string? source = null, int? budget = null)
    {
        var envFile = Path.Combine(_work, "env");
        File.WriteAllText(envFile, $"""
            VAULT_SOURCE={source ?? _source}
            VAULT_BACKEND=local
            VAULT_BUCKET={_bucket}
            VAULT_CRYPT_PASSWORD=a-password-that-does-not-live-on-homelab
            VAULT_CRYPT_SALT=and-a-salt-that-does-not-either
            VAULT_PUSH_HEALTHCHECK_URL={_healthchecks.PingUrl(_healthchecks.VaultUuid)}

            """);

        var start = new ProcessStartInfo("bash", [Path.Combine(Repository.Root(), "scripts", "vault-push.sh")])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _work,
        };
        start.Environment["WPBL_ENV_FILE"] = envFile;
        // Its own lock file, so a test run does not collide with the real nightly job on
        // the machine these tests are running on — which is, on Homelab, the same machine.
        start.Environment["VAULT_PUSH_LOCKFILE"] = Path.Combine(_work, "lock");
        // And its own cycle bookkeeping, for the same reason twice over: the default is a
        // path on Homelab, and a test that read the real one would both scribble on the
        // nightly job's state and inherit a store it has never seen.
        start.Environment["VAULT_PUSH_STATE_DIR"] = Path.Combine(_work, "verify-state");
        if (budget is not null)
            start.Environment["VERIFY_BUDGET"] = budget.Value.ToString();
        if (dryRun)
            start.Environment["DRY_RUN"] = "1";

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private RecordedPing[] Pings() => [.. _healthchecks.Alerts];

    private string[] VaultObjects() =>
        [.. Directory.GetFiles(_bucket, "*", SearchOption.AllDirectories)];

    [Fact]
    public void AVerifiedPush_PingsSuccessAndSaysWhatItCovered()
    {
        var (exit, output) = Push();

        Assert.Equal(0, exit);
        // Both halves of the claim, because since B2's free tier stopped funding a
        // whole-store cryptcheck they are different claims: everything is present at the
        // right size, and *this many* were read back and decrypted tonight.
        Assert.Contains("present: all 3 files", output);
        Assert.Contains("verified: 3 files present and correctly sized, 3 proven byte-for-byte tonight, 0 of 3", output);
        Assert.Single(Pings(), ping => ping.Type == "success");
    }

    [Fact]
    public void TheBacklogIsProvenASliceANight_AndThenGoesRoundAgain()
    {
        // The shape the 2,500-a-day cap forces: no night can cryptcheck ~24,000 objects,
        // so each night proves a slice, oldest first, and the store is covered a cycle at
        // a time. VERIFY_BUDGET=1 is the same arithmetic over three files.
        var (firstExit, first) = Push(budget: 1);
        Assert.Equal(0, firstExit);
        Assert.Contains("1 proven byte-for-byte tonight, 2 of 3 still to prove", first);
        Assert.Contains("about 2 more nights", first);

        Assert.Contains("1 proven byte-for-byte tonight, 1 of 3 still to prove", Push(budget: 1).Output);

        var (thirdExit, third) = Push(budget: 1);
        Assert.Equal(0, thirdExit);
        Assert.Contains("1 proven byte-for-byte tonight, 0 of 3 still to prove", third);

        // And then it starts over rather than stopping: "proven in June" is a claim about
        // June, and the rolling proof exists to keep the claim current.
        Assert.Contains("cycle complete", Push(budget: 1).Output);

        // Green on every one of those nights, and that is the honest part: a night that
        // proves a slice is still a night the whole store was checked for presence.
        Assert.Equal(4, Pings().Count(ping => ping.Type == "success"));
        Assert.DoesNotContain(Pings(), ping => ping.Type == "fail");
    }

    [Fact]
    public void ANightThatPushedSomethingNew_ProvesThatInFullWhateverTheBudget()
    {
        // The delta is the part that is never rationed: whatever tonight actually moved is
        // cryptchecked in full, so the weakest guarantee in the store is always about old
        // objects that have not changed, never about the bytes that just arrived.
        Push(budget: 1);

        // Stamped just after the watermark the first run left, and then waited past, so
        // the file lands squarely inside the window the delta is defined as — rather than
        // a second either side of it, which is what a wall-clock guess would be racing.
        var watermark = DateTime.Parse(
            File.ReadAllText(Path.Combine(_work, "verify-state", "last-green")).Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
        var rolled = Path.Combine(_source, "wpbl-access", "access.log.2026-09-04.gz");
        File.WriteAllText(rolled, "tonight's roll");
        File.SetLastWriteTimeUtc(rolled, watermark.AddSeconds(1));
        while (DateTime.UtcNow <= watermark.AddSeconds(3))
            Thread.Sleep(200);

        var (exit, output) = Push(budget: 1);

        Assert.Equal(0, exit);
        Assert.Contains("delta since", output);
        Assert.Contains("1 files decrypt to matching hashes", output);
    }

    [Fact]
    public void NothingLeavesHomelabReadable_NeitherContentsNorNames()
    {
        Push();

        // The contents. This is the decision ANALYTICS.md makes about visitor addresses,
        // enforced: they are ciphertext before a byte leaves the machine.
        foreach (var stored in VaultObjects())
            Assert.DoesNotContain("203.0.113.44", File.ReadAllText(stored));

        // And the names, which matter for the same reason at one remove: a bucket listing
        // that reads `wpbl-access/access.log.2026-08-30.gz` tells its holder what this
        // machine does, when, and what is worth asking for.
        var names = string.Join('\n', VaultObjects());
        Assert.DoesNotContain("access.log", names);
        Assert.DoesNotContain("wpbl-access", names);
        Assert.DoesNotContain("frozen-capture", names);
    }

    [Fact]
    public void TheCategoryIsWhateverIsUnderTheDirectory_NotAListInTheScript()
    {
        // ADR-0009's contract: enrolment is being under the directory. A thing put there
        // tonight is in the Vault tomorrow with nothing edited, and there is deliberately
        // no allow-list here to forget to update.
        Write(Path.Combine("something-new", "notes.txt"), "enrolled by being here");

        var (exit, output) = Push();

        Assert.Equal(0, exit);
        Assert.Contains("verified: 4 files present and correctly sized, 4 proven byte-for-byte tonight", output);
    }

    [Fact]
    public void AVaultThatCannotBeReadBack_NeverPingsGreen()
    {
        Push();
        _healthchecks.Alerts.Clear();

        // The failure the 90-day prior-version window exists to survive: a compromised
        // Homelab, or a corrupting storage provider, leaving objects of the right size and
        // age in place. `rclone copy` skips these silently — size and modtime match — so
        // if the ping followed the copy the switch would stay green until the last good
        // version expired. It follows the cryptcheck instead.
        foreach (var stored in VaultObjects())
        {
            var stamp = File.GetLastWriteTimeUtc(stored);
            var length = new FileInfo(stored).Length;
            File.WriteAllBytes(stored, new byte[length]);
            File.SetLastWriteTimeUtc(stored, stamp);
        }

        var (exit, output) = Push();

        Assert.NotEqual(0, exit);
        Assert.Contains("does not hold what Homelab holds", output);
        Assert.DoesNotContain(Pings(), ping => ping.Type == "success");
        Assert.Contains(Pings(), ping => ping.Type == "fail");
    }

    [Fact]
    public void AnEmptySource_IsRefusedRatherThanVerified()
    {
        // A check with nothing in scope passes instantly and silently, which is
        // indistinguishable in an exit code from a verified copy. An unmounted disk, a
        // skewed clock or a source that was never populated would otherwise verify nothing
        // and then ping success — the one thing a dead-man's switch cannot survive.
        var empty = Path.Combine(_work, "empty");
        Directory.CreateDirectory(empty);

        var (exit, output) = Push(source: empty);

        Assert.NotEqual(0, exit);
        Assert.Contains("refusing to call that a verified push", output);
        Assert.DoesNotContain(Pings(), ping => ping.Type == "success");
    }

    [Fact]
    public void AMissingContractDirectory_IsAnAlert_NotSomethingToCreate()
    {
        // Conjuring the directory would turn "the disk is not mounted" into a green run
        // over an empty tree, and the green run is what gets believed.
        var absent = Path.Combine(_work, "not-mounted", "wpbl-only");

        var (exit, output) = Push(source: absent);

        Assert.NotEqual(0, exit);
        Assert.Contains("is the disk holding it mounted", output);
        Assert.False(Directory.Exists(absent));
        Assert.Contains(Pings(), ping => ping.Type == "fail");
    }

    [Fact]
    public void ADeletionOnHomelab_DoesNotReachTheVault()
    {
        Push();
        var afterFirstPush = VaultObjects().Length;

        // `copy`, never `sync` — the standing rule, and here the key could not delete
        // even if the flag were added. The only drift allowed is "the Vault holds
        // something Homelab no longer does", which is the direction that saves the day
        // someone clears the wrong directory.
        File.Delete(Path.Combine(_source, "wpbl-access", "access.log.2026-08-30.gz"));

        var (exit, _) = Push();

        Assert.Equal(0, exit);
        Assert.Equal(afterFirstPush, VaultObjects().Length);
    }

    [Fact]
    public void ADryRun_TransfersNothingAndLeavesTheSwitchAlone()
    {
        // A /start that is never finished reads as "the nightly push is overdue" to
        // whoever is paged, so a dry run must not touch the switch at either end.
        var (exit, output) = Push(dryRun: true);

        Assert.Equal(0, exit);
        Assert.Contains("switch untouched", output);
        Assert.Empty(VaultObjects());
        Assert.Empty(Pings());
    }
}
