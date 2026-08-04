using System.Text;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Configuration;
using Testcontainers.Minio;

namespace WpblStats.Tests.Harness;

/// <summary>
/// One MinIO container shared by every test in the collection — the S3 stand-in for the
/// Spaces bucket, in the same idiom as <see cref="PostgresFixture"/>. Each test gets its
/// own bucket via <see cref="CreateSeededBucketAsync"/>, seeded with the root key, and
/// reads it back through a deliberately read-only key: ingest's Spaces credential is
/// read-only on the bucket, so the contract runs on exactly that credential.
/// </summary>
public sealed class MinioFixture : IAsyncLifetime
{
    public const string ReadOnlyAccessKey = "wpbl-ingest";
    public const string ReadOnlySecretKey = "wpbl-ingest-secret";

    /// <summary>
    /// What ingest's Spaces key is allowed to do: read objects and list the bucket, and
    /// nothing else. Listing is not optional — the store polls prefixes — so MinIO's
    /// builtin <c>readonly</c> policy (get, no list) is too narrow to model it.
    /// </summary>
    private const string ReadOnlyPolicy = """
        {
          "Version": "2012-10-17",
          "Statement": [
            {
              "Effect": "Allow",
              "Action": ["s3:GetObject", "s3:ListBucket", "s3:GetBucketLocation"],
              "Resource": ["arn:aws:s3:::wpbl-archive-*", "arn:aws:s3:::wpbl-archive-*/*"]
            }
          ]
        }
        """;

    // Pinned like postgres:17-alpine: the module's default image predates the `mc admin
    // policy` syntax used below.
    private readonly MinioContainer _container =
        new MinioBuilder("minio/minio:RELEASE.2025-09-07T16-13-09Z")
            .WithResourceMapping(Encoding.UTF8.GetBytes(ReadOnlyPolicy), "/tmp/read-only-policy.json")
            .Build();

    private int _bucketCounter;

    public string ServiceUrl => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        await McAsync("alias", "set", "local", "http://localhost:9000", _container.GetAccessKey(), _container.GetSecretKey());
        await McAsync("admin", "user", "add", "local", ReadOnlyAccessKey, ReadOnlySecretKey);
        await McAsync("admin", "policy", "create", "local", "wpbl-read-only", "/tmp/read-only-policy.json");
        await McAsync("admin", "policy", "attach", "local", "wpbl-read-only", "--user", ReadOnlyAccessKey);
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>Creates a fresh bucket holding exactly the given objects, and returns its name.</summary>
    public async Task<string> CreateSeededBucketAsync(params (string Key, string Content)[] objects)
    {
        var bucket = $"wpbl-archive-{Interlocked.Increment(ref _bucketCounter)}";

        using var root = CreateClient(_container.GetAccessKey(), _container.GetSecretKey());
        await root.PutBucketAsync(bucket);
        foreach (var (key, content) in objects)
            await root.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = content });

        return bucket;
    }

    /// <summary>An S3 client on the container, for tests that need one directly.</summary>
    public IAmazonS3 CreateClient(string accessKey, string secretKey) =>
        new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), new AmazonS3Config
        {
            ServiceURL = ServiceUrl,
            // MinIO is addressed by host and port, so bucket-in-hostname URLs don't resolve.
            ForcePathStyle = true,
        });

    /// <summary>The configuration an app would hold to read this bucket through the S3 store.</summary>
    public IConfiguration ReadOnlyConfiguration(string bucket) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Archive:Store"] = "s3",
            ["Archive:ServiceUrl"] = ServiceUrl,
            ["Archive:ForcePathStyle"] = "true",
            ["Archive:Bucket"] = bucket,
            // MinIO accepts any signing region; production's is nyc3.
            ["Archive:Region"] = "us-east-1",
            ["Archive:AccessKey"] = ReadOnlyAccessKey,
            ["Archive:SecretKey"] = ReadOnlySecretKey,
        }).Build();

    private async Task McAsync(params string[] arguments)
    {
        // Keep mc's config off /root, which the image's runtime user may not own.
        string[] command = ["mc", "--config-dir", "/tmp/mc", .. arguments];
        var result = await _container.ExecAsync(command);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(
                $"'{string.Join(' ', command)}' failed ({result.ExitCode}): {result.Stderr}{result.Stdout}");
    }
}

[CollectionDefinition(Name)]
public sealed class MinioCollection : ICollectionFixture<MinioFixture>
{
    public const string Name = "minio";
}
