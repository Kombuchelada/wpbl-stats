using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using WpblStats.Core.Archive;

namespace WpblStats.Capture;

/// <summary>Hosts capture inside an application — in production, a container of its own.</summary>
public static class FeedCapture
{
    /// <summary>
    /// Registers the recorder, its working copy, and the disk-to-bucket sync. Unlike
    /// ingest, this leaves .NET's default alone: a background service that throws takes
    /// the host down, the container restarts, and capture is listening again within
    /// seconds. Capture is irreplaceable, so dying loudly beats carrying on quietly
    /// (ADR-0003).
    /// </summary>
    public static IServiceCollection AddFeedCapture(this IServiceCollection services, IConfiguration configuration)
    {
        var options = CaptureOptions.From(configuration);
        services.AddSingleton(options);
        services.AddSingleton(provider => new WorkingCopy(
            options.WorkingCopy, provider.GetRequiredService<ILogger<WorkingCopy>>()));
        services.AddSingleton(provider => new PrestoFeed(
            // The timeout covers REST calls only — a websocket is opened on its own
            // socket, not through this client, and is meant to stay open for hours.
            new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
            provider.GetRequiredService<CaptureOptions>()));
        services.AddSingleton(provider => new LeagueSite(
            new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
            provider.GetRequiredService<CaptureOptions>()));
        services.AddSingleton(provider => new Heartbeat(
            new HttpClient { Timeout = TimeSpan.FromSeconds(10) },
            provider.GetRequiredService<CaptureOptions>(),
            provider.GetRequiredService<ILogger<Heartbeat>>()));

        // The one credentialled dependency: capture's Spaces key is read-write on the
        // Archive bucket and nothing else. Registered by TryAdd so a test can hand in a
        // writer that fails on demand.
        services.TryAddSingleton(_ => ArchiveStoreFactory.CreateWriter(configuration));

        // Ordering matters: the lock is taken before anything opens a socket.
        services.AddHostedService<WorkingCopyLock>();
        services.AddHostedService<ScheduleWatcher>();
        services.AddHostedService<LeagueSiteCapture>();
        services.AddHostedService<ArchiveSync>();
        return services;
    }
}
