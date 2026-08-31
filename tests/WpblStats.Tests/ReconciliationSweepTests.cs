using System.Diagnostics;
using Npgsql;
using Testcontainers.PostgreSql;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// <c>scripts/reconciliation-check.sh</c> — the 05:00 nightly sweep, and after ADR-0011 the
/// only thing that says a parser bug shipped for the roughly half of disagreements that
/// carry no cause (issue #169).
///
/// <para>
/// It now reports two findings that mean opposite things. **Past the window** says the
/// provider has stopped correcting a game, so waiting will not fix it. **Unattributed**
/// says this site may be misreading a game while its figures publish as the league's. The
/// two go to two switches, because <c>heartbeat /fail</c> holds a switch down until a
/// later clean run and healthchecks.io mails on a change of status rather than on a ping —
/// so a standing past-window finding sharing the switch would swallow every unattributed
/// finding that arrived under it. The reasoning is written out in the script's header and
/// in <c>deploy/MONITORING.md</c>; the tests below are what stops it being undone quietly.
/// </para>
///
/// <para>
/// The script is run for real, against a real Postgres it reaches the way it reaches the
/// droplet's — <c>docker exec … psql</c> — and against <see cref="FakeHealthchecks"/>
/// serving both ping URLs. So what is asserted is the SQL's answer and the switch the
/// answer landed on, not how either is written.
/// </para>
/// </summary>
public sealed class ReconciliationSweepTests : IAsyncLifetime
{
    /// <summary>A discrepancy shape <c>QuarantineCauses</c> attributes to this site's reading.</summary>
    private const string OursReason =
        "Alyssa Coria matches no rostered player for either team";

    /// <summary>A shape it attributes to the feed.</summary>
    private const string FeedReason =
        "play 41 has no description and no batter";

    /// <summary>
    /// The shape that carries no cause at all, and the reason this ticket exists. All
    /// twelve of <c>qik38y6p8336rqzc</c>'s discrepancies were this.
    /// </summary>
    private const string BareReason =
        "Marisol Vance: derived 9 at-bats, boxscore 6";

    /// <summary>
    /// Its own container rather than the shared <see cref="PostgresFixture"/>: the sweep
    /// reaches the database by `docker exec`ing into it by name, so this test needs the
    /// container's name and needs the roles named the way the droplet names them — the
    /// script's own defaults, which is what production actually runs with.
    /// </summary>
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("wpbl")
        .WithUsername("wpbl")
        .WithPassword("wpbl")
        .Build();

    private FakeHealthchecks _healthchecks = null!;
    private string _work = null!;
    private string _connection = null!;

    public async Task InitializeAsync()
    {
        _healthchecks = await FakeHealthchecks.StartAsync();
        _work = Directory.CreateTempSubdirectory("reconciliation-sweep").FullName;
        await _postgres.StartAsync();
        _connection = _postgres.GetConnectionString();

        // Only the four columns the sweep reads, with the types the model snapshot gives
        // them. A fuller schema would say nothing more and would need maintaining next to
        // one that already exists.
        await Sql("""
            CREATE TABLE "Games" (
                "ProviderId"        text PRIMARY KEY,
                "CompletedAt"       timestamp with time zone,
                "ScheduledStart"    timestamp with time zone,
                "QuarantineReasons" text[] NOT NULL DEFAULT '{}'
            )
            """);
    }

    public async Task DisposeAsync()
    {
        await _postgres.DisposeAsync();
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

    private async Task Sql(string sql)
    {
        await using var connection = new NpgsqlConnection(_connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>A quarantined game that finished <paramref name="daysAgo"/> days ago.</summary>
    private async Task Quarantine(string providerId, int daysAgo, params string[] reasons)
    {
        await using var connection = new NpgsqlConnection(_connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO "Games" ("ProviderId", "CompletedAt", "QuarantineReasons")
            VALUES (@id, now() - (interval '1 day' * @days), @reasons)
            """,
            connection);
        command.Parameters.AddWithValue("id", providerId);
        command.Parameters.AddWithValue("days", daysAgo);
        command.Parameters.AddWithValue("reasons", reasons);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>One run of the sweep, exactly as cron runs it.</summary>
    private (int Exit, string Output) Run(string container = "", bool dryRun = false)
    {
        var envFile = Path.Combine(_work, "reconciliation.env");
        File.WriteAllText(envFile, $"""
            RECONCILIATION_HEALTHCHECK_URL={_healthchecks.PingUrl(_healthchecks.SweepUuid)}
            UNATTRIBUTED_HEALTHCHECK_URL={_healthchecks.PingUrl(_healthchecks.UnattributedUuid)}
            POSTGRES_CONTAINER={(container.Length > 0 ? container : ContainerName)}
            RECONCILIATION_DAYS=12

            """);

        var start = new ProcessStartInfo("bash", [Path.Combine(Repository.Root(), "scripts", "reconciliation-check.sh")])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _work,
        };
        start.Environment["WPBL_ENV_FILE"] = envFile;
        if (dryRun)
            start.Environment["DRY_RUN"] = "1";

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    /// <summary>The container name the script will `docker exec` into.</summary>
    private string ContainerName => _postgres.Name.TrimStart('/');

    private RecordedPing[] Sweep() =>
        [.. _healthchecks.Alerts.Where(a => a.Check == _healthchecks.SweepUuid && a.Type != "start")];

    private RecordedPing[] Unattributed() =>
        [.. _healthchecks.Alerts.Where(a => a.Check == _healthchecks.UnattributedUuid && a.Type != "start")];

    [Fact]
    public void NothingQuarantined_TakesBothSwitchesGreenAndEachSaysWhichItIs()
    {
        var (exit, _) = Run();

        Assert.Equal(0, exit);

        // Two green pings that read identically would leave whoever opens the dashboard
        // unable to tell which check they are looking at, which is most of the point of
        // there being two.
        var sweep = Assert.Single(Sweep());
        Assert.Equal("success", sweep.Type);
        Assert.Contains("PAST WINDOW", sweep.Body);

        var unattributed = Assert.Single(Unattributed());
        Assert.Equal("success", unattributed.Type);
        Assert.Contains("UNATTRIBUTED", unattributed.Body);
    }

    [Fact]
    public async Task AGamePastTheWindow_IsAFindingOnTheSweepSwitchOnly()
    {
        await Quarantine("dtksss0az7dpa97f", daysAgo: 20, FeedReason);

        Run();

        var sweep = Assert.Single(Sweep());
        Assert.Equal("fail", sweep.Type);
        // Named, because an alert that only says "a game" sends its reader back to the
        // site to find out which.
        Assert.Contains("dtksss0az7dpa97f", sweep.Body);
        Assert.Contains("https://wpblstats.com/games/dtksss0az7dpa97f", sweep.Body);

        // The other switch has nothing to say about it, and says so rather than staying
        // silent — silence here is indistinguishable from a sweep that stopped running.
        var unattributed = Assert.Single(Unattributed());
        Assert.Equal("success", unattributed.Type);
    }

    [Fact]
    public async Task AGameStillInsideTheWindow_IsNotAPastWindowFinding()
    {
        await Quarantine("qk2oug9ikob2a1hl", daysAgo: 3, FeedReason);

        Run();

        var sweep = Assert.Single(Sweep());
        Assert.Equal("success", sweep.Type);
        // The green ping still has to account for it, or a game inside the window looks
        // like no game at all. Asserted as the whole sentence: "1" alone also appears in
        // "12-day", so the digit passes with nothing quarantined.
        Assert.Contains("1 quarantined, all still inside the 12-day watch window", sweep.Body);
    }

    [Fact]
    public async Task AnUnattributedDisagreement_IsAFindingEvenInsideTheWindow()
    {
        // Window or no window is the difference between the two findings: waiting cannot
        // fix a parser that is misreading a play, so there is nothing to wait for.
        await Quarantine("qik38y6p8336rqzc", daysAgo: 1, BareReason);

        Run();

        var unattributed = Assert.Single(Unattributed());
        Assert.Equal("fail", unattributed.Type);
        Assert.Contains("qik38y6p8336rqzc", unattributed.Body);
        Assert.Contains("https://wpblstats.com/games/qik38y6p8336rqzc", unattributed.Body);
        // The shape itself, so the reader can start on the parser rather than on the site.
        Assert.Contains("derived 9 at-bats, boxscore 6", unattributed.Body);

        var sweep = Assert.Single(Sweep());
        Assert.Equal("success", sweep.Type);
    }

    [Theory]
    [InlineData(OursReason)]
    [InlineData("Priya Raghunathan is on neither roster")]
    [InlineData("Devon Ilagan has no boxscore entry for this game")]
    [InlineData(FeedReason)]
    [InlineData("the league published a corrupted clause in play 63")]
    [InlineData("a boxscore batter carries a stat line but no id")]
    public async Task ADisagreementQuarantineCausesCanAttribute_IsNotAnUnattributedFinding(string reason)
    {
        await Quarantine("mksw641s8uwrx6vp", daysAgo: 1, reason);

        Run();

        var unattributed = Assert.Single(Unattributed());
        Assert.Equal("success", unattributed.Type);
    }

    [Fact]
    public async Task ATeamTotalsShape_IsUnattributed()
    {
        // The judgement call in this ticket. `team totals` classifies to prose, but the
        // prose says a play "was read wrong without it being clear which" — it names no
        // party and it is deliberately absent from the narrowed archive gate (ADR-0011),
        // so nothing else in the system is going to tell anybody about it.
        await Quarantine("8alsgvzc90ypwphl", daysAgo: 1, "derived team totals disagree for the away side");

        Run();

        var unattributed = Assert.Single(Unattributed());
        Assert.Equal("fail", unattributed.Type);
    }

    [Fact]
    public async Task AGameWithOneAttributedReasonAmongMany_IsAttributed()
    {
        // QuarantineCauses classifies a game, not a discrepancy, first match wins. A game
        // whose cause has been established should not also arrive as "nobody knows why".
        await Quarantine("ppkwakaltuvio20t", daysAgo: 1, BareReason, OursReason, BareReason);

        Run();

        Assert.Equal("success", Assert.Single(Unattributed()).Type);
    }

    [Fact]
    public async Task AStandingPastWindowFinding_DoesNotHoldTheUnattributedSwitchDown()
    {
        // The whole reason there are two switches. healthchecks.io notifies on a change of
        // status, not on a ping, so a /fail against a check already down mails nobody —
        // and a past-window finding never clears on its own. Sharing one switch would mean
        // the unattributed finding, which after ADR-0011 is the only remaining signal that
        // a parser bug shipped, arriving to silence for as long as one old game sits there.
        await Quarantine("dtksss0az7dpa97f", daysAgo: 20, FeedReason);
        Run();

        Assert.Equal("fail", Assert.Single(Sweep()).Type);
        Assert.Equal("success", Assert.Single(Unattributed()).Type);

        await Quarantine("qik38y6p8336rqzc", daysAgo: 1, BareReason);
        Run();

        // The sweep switch stays down, correctly, and says nothing new. The unattributed
        // switch goes green → red, which is the transition healthchecks.io actually mails.
        Assert.Equal(["fail", "fail"], Sweep().Select(a => a.Type));
        Assert.Equal(["success", "fail"], Unattributed().Select(a => a.Type));
    }

    [Fact]
    public async Task AGameThatIsBothFindings_IsReportedOnBothSwitches()
    {
        await Quarantine("qik38y6p8336rqzc", daysAgo: 20, BareReason);

        Run();

        var sweep = Assert.Single(Sweep());
        var unattributed = Assert.Single(Unattributed());
        Assert.Equal("fail", sweep.Type);
        Assert.Equal("fail", unattributed.Type);
        Assert.Contains("qik38y6p8336rqzc", sweep.Body);
        Assert.Contains("qik38y6p8336rqzc", unattributed.Body);
    }

    [Fact]
    public async Task TheTwoFindingsDoNotReadAsEachOther()
    {
        await Quarantine("dtksss0az7dpa97f", daysAgo: 20, FeedReason);
        await Quarantine("qik38y6p8336rqzc", daysAgo: 1, BareReason);

        Run();

        var sweep = Assert.Single(Sweep()).Body;
        var unattributed = Assert.Single(Unattributed()).Body;

        // ADR-0011: "either the wording separates them or the person reading the alert at
        // 05:00 cannot tell which they have". Each says what it is and does not borrow the
        // other's sentence.
        Assert.Contains("PAST WINDOW", sweep);
        Assert.DoesNotContain("UNATTRIBUTED", sweep);
        Assert.Contains("no correction the provider publishes can reach", sweep);

        Assert.Contains("UNATTRIBUTED", unattributed);
        Assert.DoesNotContain("PAST WINDOW", unattributed);
        Assert.Contains("parser", unattributed);

        // And each names only its own game, or the reader is back to guessing.
        Assert.DoesNotContain("qik38y6p8336rqzc", sweep);
        Assert.DoesNotContain("dtksss0az7dpa97f", unattributed);
    }

    [Fact]
    public void ARunThatCannotReachTheDatabase_TakesBothSwitchesDown()
    {
        // A sweep that did not run found neither thing. Leaving one switch green would be
        // a check that means "nothing was looked at" while showing "all clear", which is
        // the exact failure the switches exist to refuse.
        var (exit, _) = Run(container: "wpbl-postgres-that-is-not-there");

        Assert.NotEqual(0, exit);
        Assert.Equal("fail", Assert.Single(Sweep()).Type);
        Assert.Equal("fail", Assert.Single(Unattributed()).Type);
    }

    [Fact]
    public async Task ADryRun_TouchesNeitherSwitch()
    {
        await Quarantine("dtksss0az7dpa97f", daysAgo: 20, FeedReason);
        await Quarantine("qik38y6p8336rqzc", daysAgo: 1, BareReason);

        var (exit, output) = Run(dryRun: true);

        Assert.Equal(0, exit);
        Assert.Empty(_healthchecks.Alerts);
        // It still says what it found, which is what a dry run is for.
        Assert.Contains("dtksss0az7dpa97f", output);
        Assert.Contains("qik38y6p8336rqzc", output);
    }

    [Fact]
    public void AnUnconfiguredSecondSwitch_SaysSoOnItsOwnAccount()
    {
        // heartbeat() latches its "nothing is watching this job" line so it is said once
        // per run. One latch shared by two switches would let the first switch's message
        // stand for both, and an unconfigured second switch would be silent about being
        // unconfigured — a watcher that looks installed and is not.
        var envFile = Path.Combine(_work, "half-configured.env");
        File.WriteAllText(envFile, $"""
            RECONCILIATION_HEALTHCHECK_URL={_healthchecks.PingUrl(_healthchecks.SweepUuid)}
            UNATTRIBUTED_HEALTHCHECK_URL=
            POSTGRES_CONTAINER={ContainerName}
            RECONCILIATION_DAYS=12

            """);

        var start = new ProcessStartInfo("bash", [Path.Combine(Repository.Root(), "scripts", "reconciliation-check.sh")])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _work,
        };
        start.Environment["WPBL_ENV_FILE"] = envFile;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();

        Assert.Contains("UNATTRIBUTED_HEALTHCHECK_URL", output);
        Assert.Contains("nothing is watching", output);
    }

    [Fact]
    public async Task AReasonCarryingSqlPunctuation_IsMatchedLiterallyAndReachesTheAlertIntact()
    {
        // The matching is `strpos`, not `LIKE`, so `_` and `%` are ordinary characters on
        // both sides — the same literal, ordinal Contains that QuarantineCauses does. An
        // apostrophe has to survive the trip too: QuarantineCauses' own prose already says
        // "a player's name", so a fragment or a reason acquiring one is a matter of when.
        await Quarantine(
            "qik38y6p8336rqzc",
            daysAgo: 1,
            "a player's line: derived 100% of 9_at-bats, boxscore 6 | see play 41");

        var (exit, _) = Run();

        Assert.Equal(0, exit);
        var unattributed = Assert.Single(Unattributed());
        Assert.Equal("fail", unattributed.Type);
        // `|` is the field separator psql was called with, so it is stripped rather than
        // allowed to split the row into columns that are not there.
        Assert.Contains("a player's line: derived 100% of 9_at-bats, boxscore 6", unattributed.Body);
    }

    [Fact]
    public async Task AReasonThatOnlyLooksLikeAnAttributedOne_IsStillAFinding()
    {
        // `no_boxscore entry` is one character from the attributed fragment `no boxscore
        // entry`, and under `LIKE '%no boxscore entry%'` the `_` in a *fragment* would
        // wildcard. Matching literally is what keeps a near-miss a finding instead of
        // silently excusing it.
        await Quarantine("8alsgvzc90ypwphl", daysAgo: 1, "Devon Ilagan has no_boxscore entry anywhere");

        Run();

        Assert.Equal("fail", Assert.Single(Unattributed()).Type);
    }

    [Fact]
    public void TheFragmentsItAttributesOn_AreTheOnesQuarantineCausesActuallyUses()
    {
        // The sweep is SQL and cannot call the classifier, so the six fragments are
        // written out twice. If a sibling renames one in QuarantineCauses and this file
        // does not follow, the sweep does not fail — it goes quiet, reclassifying an
        // attributed game as unattributed or the reverse. This is the thing that says so.
        var script = File.ReadAllLines(Path.Combine(Repository.Root(), "scripts", "reconciliation-check.sh"));
        var causes = File.ReadAllText(Path.Combine(
            Repository.Root(), "src", "WpblStats.Core", "Curation", "QuarantineCauses.cs"));

        var fragments = script
            .SkipWhile(line => !line.StartsWith("ATTRIBUTED_FRAGMENTS=(", StringComparison.Ordinal))
            .Skip(1)
            .TakeWhile(line => !line.StartsWith(")", StringComparison.Ordinal))
            .Select(line => line.Trim())
            .Where(line => line.StartsWith('\''))
            .Select(line => line.Trim('\''))
            .ToArray();

        Assert.Equal(6, fragments.Length);
        foreach (var fragment in fragments)
            Assert.Contains(fragment, causes, StringComparison.Ordinal);

        // `team totals` is the shape deliberately left out: it classifies to prose but
        // attributes to nobody, so it is a finding rather than an attribution. Asserted so
        // that adding it here is a decision somebody has to make on purpose.
        Assert.DoesNotContain("team totals", fragments);
    }
}
