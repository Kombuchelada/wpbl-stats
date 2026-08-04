using Amazon.Runtime;
using Amazon.S3;
using Microsoft.Extensions.Configuration;

namespace WpblStats.Core.Archive;

/// <summary>
/// Builds the <see cref="IArchiveStore"/> an app should read through, from its
/// configuration. One build serves both topologies: a local archive directory in
/// development and tests, the Spaces bucket in production.
/// </summary>
/// <remarks>
/// Settings live under <c>Archive:</c>. <c>Store</c> selects the implementation —
/// <c>filesystem</c> (the default) reads <c>Root</c>; <c>s3</c> reads <c>Bucket</c>,
/// <c>ServiceUrl</c>, <c>Region</c>, <c>AccessKey</c> and <c>SecretKey</c>, plus optional
/// <c>ForcePathStyle</c> (needed by bucket-in-path servers such as MinIO; Spaces uses the
/// default virtual-host style).
/// </remarks>
public static class ArchiveStoreFactory
{
    public static IArchiveStore Create(IConfiguration configuration) => (IArchiveStore)Build(configuration);

    /// <summary>
    /// Builds the <see cref="IArchiveWriter"/> capture's disk-to-bucket sync writes
    /// through, from the same <c>Archive:</c> settings — with the read-write key, since
    /// nothing else on the droplet may write the Archive (ADR-0003).
    /// </summary>
    public static IArchiveWriter CreateWriter(IConfiguration configuration) => (IArchiveWriter)Build(configuration);

    // Both implementations satisfy both seams — which one a caller gets to see is the
    // point of keeping them apart — so the two entry points share one switch and cast.
    private static object Build(IConfiguration configuration)
    {
        var archive = configuration.GetSection("Archive");
        var store = archive["Store"];
        return store switch
        {
            null or "" or "filesystem" => new FilesystemArchiveStore(archive["Root"] ?? "archive"),
            "s3" => CreateS3Store(archive),
            _ => throw new InvalidOperationException(
                $"Unknown archive store 'Archive:Store={store}'; expected 'filesystem' or 's3'"),
        };
    }

    private static S3ArchiveStore CreateS3Store(IConfigurationSection archive)
    {
        var credentials = new BasicAWSCredentials(
            Required(archive, "AccessKey"), Required(archive, "SecretKey"));
        var config = new AmazonS3Config
        {
            ServiceURL = Required(archive, "ServiceUrl"),
            // Required, with no default: Spaces signs regionally, so a wrong region is
            // rejected outright at nyc3 — and MinIO accepts any region, which means no
            // test can catch a bad default. Better to demand it than to guess it.
            AuthenticationRegion = Required(archive, "Region"),
            ForcePathStyle = bool.TryParse(archive["ForcePathStyle"], out var pathStyle) && pathStyle,
        };

        // The client lives as long as the store does, which is as long as the app: its
        // connection pool is meant to be shared, not opened per read.
        return new S3ArchiveStore(new AmazonS3Client(credentials, config), Required(archive, "Bucket"));
    }

    private static string Required(IConfigurationSection archive, string key) =>
        archive[key] is { Length: > 0 } value
            ? value
            // Name the setting: a deploy missing one should say so, rather than failing
            // later inside the SDK.
            : throw new InvalidOperationException($"The s3 archive store needs '{archive.Path}:{key}'");
}
