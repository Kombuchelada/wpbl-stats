using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The harness is the only witness a CI-only failure leaves behind, so what it says when a
/// page fails is itself worth a test. A page that throws is answered with a 500 and the
/// throw goes to the host's log, which the test host discards when the test ends — leaving
/// a status code and nothing to diagnose (issue #56).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class SiteHarnessTests(PostgresFixture postgres)
{
    [Fact]
    public async Task AFailedPage_IsReportedWithTheExceptionTheSiteThrew()
    {
        await using var site = await SiteHarness.StartAsync(postgres, services =>
            services.AddSingleton<IStartupFilter>(new FaultingTail("/boom", "the page threw on purpose")));

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => site.GetPageAsync("/boom"));

        Assert.Contains("/boom", failure.Message, StringComparison.Ordinal);
        Assert.Contains("500", failure.Message, StringComparison.Ordinal);
        Assert.Contains("the page threw on purpose", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASuccessfulPage_IsReturnedAsRendered()
    {
        await using var site = await SiteHarness.StartAsync(postgres);

        Assert.Contains("<html", await site.GetHomePageAsync(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Every test in this collection shares one Postgres container with a 100-connection
    /// limit, so a site that leaves its connections behind is a slow leak that the suite
    /// eventually runs into — as a 500 from an unrelated test, minutes later (issue #56).
    /// </summary>
    [Fact]
    public async Task AFinishedSite_LeavesNoConnectionOpen()
    {
        var before = await postgres.CountConnectionsAsync();

        for (var i = 0; i < 3; i++)
        {
            await using var site = await SiteHarness.StartAsync(postgres);
            // Ingesting as well as rendering: both reach the database, and a helper that
            // opened its own connection would leak one the host's disposal cannot reach.
            await site.IngestGamesIndexAsync("games-index-20260803T031324Z.json");
            await site.GetHomePageAsync();
        }

        // Postgres reaps a closed backend on its own clock, so the count is settled for
        // rather than sampled. Unlike the harness's wait helpers this loop does not fail
        // on timeout: running out of time is the assertion's business, below.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        int after;
        while ((after = await postgres.CountConnectionsAsync()) > before && DateTime.UtcNow < deadline)
            await Task.Delay(100);

        Assert.True(after <= before,
            $"Three sites came and went and left {after - before} connections open; the container allows 100.");
    }

    /// <summary>
    /// Throws for one path, from the tail of the pipeline — behind the exception handler,
    /// which is where a faulting page sits. Registered as a startup filter because the
    /// harness's fault-injection seam is the service collection, not the pipeline.
    /// </summary>
    private sealed class FaultingTail(string path, string message) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                next(app);
                app.Use(async (context, proceed) =>
                {
                    if (context.Request.Path == path)
                        throw new InvalidOperationException(message);
                    await proceed();
                });
            };
    }
}
