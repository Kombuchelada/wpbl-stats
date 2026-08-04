using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace WpblStats.Ingest;

/// <summary>Hosts the ingest job inside an application (ADR-0003: the web process).</summary>
public static class ArchiveIngest
{
    /// <summary>
    /// Registers the ingest job as a hosted background service, and overrides .NET's
    /// default of tearing the host down when a background service throws. A host that
    /// also serves the site must survive its background job: ingest is replayable, so a
    /// failure costs a retry, while stopping the host would take the site off the air
    /// over a bad snapshot. <see cref="ArchiveIngestJob"/> contains its own failures at
    /// the job loop, which is where recovery actually happens; this is the backstop for
    /// anything a future change lets escape it.
    /// </summary>
    public static IServiceCollection AddArchiveIngest(this IServiceCollection services)
    {
        services.Configure<HostOptions>(options =>
            options.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore);
        services.AddHostedService<ArchiveIngestJob>();
        return services;
    }
}
