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
    public const string ReadWriteAccessKey = "wpbl-capture";
    public const string ReadWriteSecretKey = "wpbl-capture-secret";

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

    /// <summary>
    /// What capture's Spaces key is allowed to do: everything on the Archive bucket, and
    /// nothing anywhere else. The bucket-scoping is the half that matters — a key on the
    /// droplet must not be able to see unrelated buckets.
    /// </summary>
    private const string ReadWritePolicy = """
        {
          "Version": "2012-10-17",
          "Statement": [
            {
              "Effect": "Allow",
              "Action": ["s3:*"],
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
            .WithResourceMapping(Encoding.UTF8.GetBytes(ReadWritePolicy), "/tmp/read-write-policy.json")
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
        await McAsync("admin", "user", "add", "local", ReadWriteAccessKey, ReadWriteSecretKey);
        await McAsync("admin", "policy", "create", "local", "wpbl-read-write", "/tmp/read-write-policy.json");
        await McAsync("admin", "policy", "attach", "local", "wpbl-read-write", "--user", ReadWriteAccessKey);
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

    /// <summary>Creates a bucket outside the Archive's name prefix — the thing no key on
    /// the droplet is allowed to touch.</summary>
    public async Task<string> CreateUnrelatedBucketAsync()
    {
        var bucket = $"unrelated-{Interlocked.Increment(ref _bucketCounter)}";
        using var root = CreateClient(_container.GetAccessKey(), _container.GetSecretKey());
        await root.PutBucketAsync(bucket);
        return bucket;
    }

    /// <summary>Reads an object back with the root key, to check what a test wrote.</summary>
    public async Task<byte[]> ReadBytesAsync(string bucket, string key)
    {
        using var root = CreateClient(_container.GetAccessKey(), _container.GetSecretKey());
        using var response = await root.GetObjectAsync(bucket, key);
        using var buffer = new MemoryStream();
        await response.ResponseStream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    /// <summary>An S3 client on the container, for tests that need one directly.</summary>
    public IAmazonS3 CreateClient(string accessKey, string secretKey) =>
        new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), new AmazonS3Config
        {
            ServiceURL = ServiceUrl,
            // MinIO is addressed by host and port, so bucket-in-hostname URLs don't resolve.
            ForcePathStyle = true,
        });

    /// <summary>The configuration ingest would hold to read this bucket through the S3 store.</summary>
    public IConfiguration ReadOnlyConfiguration(string bucket) =>
        new ConfigurationBuilder().AddInMemoryCollection(
            ArchiveSettings(bucket, ReadOnlyAccessKey, ReadOnlySecretKey)).Build();

    /// <summary>The configuration capture would hold to sync into this bucket.</summary>
    public IConfiguration ReadWriteConfiguration(string bucket) =>
        new ConfigurationBuilder().AddInMemoryCollection(
            ArchiveSettings(bucket, ReadWriteAccessKey, ReadWriteSecretKey)).Build();

    /// <summary>The <c>Archive:</c> settings addressing this bucket with the given key.</summary>
    public Dictionary<string, string?> ArchiveSettings(string bucket, string accessKey, string secretKey) =>
        new()
        {
            ["Archive:Store"] = "s3",
            ["Archive:ServiceUrl"] = ServiceUrl,
            ["Archive:ForcePathStyle"] = "true",
            ["Archive:Bucket"] = bucket,
            // MinIO accepts any signing region; production's is nyc3.
            ["Archive:Region"] = "us-east-1",
            ["Archive:AccessKey"] = accessKey,
            ["Archive:SecretKey"] = secretKey,
        };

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
