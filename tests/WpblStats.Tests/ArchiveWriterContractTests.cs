using System.Text;
using Amazon.S3;
using Amazon.S3.Model;
using WpblStats.Core.Archive;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The write half of the archive-store seam (issue #40): capture's disk-to-bucket sync
/// pushes objects through <see cref="IArchiveWriter"/>, and every implementation must
/// store the bytes it was handed, exactly, under the key it was given.
/// </summary>
public abstract class ArchiveWriterContract
{
    /// <summary>A writer over an empty archive.</summary>
    protected abstract Task<IArchiveWriter> CreateWriterAsync();

    /// <summary>Reads back what the writer stored, out of band.</summary>
    protected abstract Task<byte[]> ReadBytesAsync(string key);

    [Fact]
    public async Task Write_StoresTheBytesItWasHanded_Exactly()
    {
        // Not valid UTF-8, on purpose: capture is byte-faithful, so the writer may not
        // assume — let alone impose — an encoding on what the provider sent.
        byte[] content = [0x7B, 0x22, 0xC3, 0xA9, 0x22, 0x00, 0xFF, 0x0A, 0x7D];
        var writer = await CreateWriterAsync();

        await writer.WriteAsync("ws/game1/2026-08-03.jsonl", content);

        Assert.Equal(content, await ReadBytesAsync("ws/game1/2026-08-03.jsonl"));
    }

    [Fact]
    public async Task Write_OverAnExistingKey_ReplacesWhatWasThere()
    {
        // How a live capture file syncs: the same key, re-written as it grows.
        var writer = await CreateWriterAsync();
        await writer.WriteAsync("ws/game1/2026-08-03.jsonl", Encoding.UTF8.GetBytes("one\n"));

        await writer.WriteAsync("ws/game1/2026-08-03.jsonl", Encoding.UTF8.GetBytes("one\ntwo\n"));

        Assert.Equal("one\ntwo\n", Encoding.UTF8.GetString(await ReadBytesAsync("ws/game1/2026-08-03.jsonl")));
    }

    [Fact]
    public async Task Write_UnderAKeyLevelThatDoesNotExistYet_Succeeds()
    {
        // The first snapshot of a game arrives under a prefix nothing has written before.
        var writer = await CreateWriterAsync();

        await writer.WriteAsync("rest/boxscore/game1/20260803T004813.260003Z.json", Encoding.UTF8.GetBytes("{}"));

        Assert.Equal("{}", Encoding.UTF8.GetString(
            await ReadBytesAsync("rest/boxscore/game1/20260803T004813.260003Z.json")));
    }
}

public sealed class FilesystemArchiveWriterTests : ArchiveWriterContract, IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("wpbl-archive-writer-").FullName;

    protected override Task<IArchiveWriter> CreateWriterAsync() =>
        Task.FromResult<IArchiveWriter>(new FilesystemArchiveStore(_root));

    protected override Task<byte[]> ReadBytesAsync(string key) =>
        File.ReadAllBytesAsync(Path.Combine(_root, key.Replace('/', Path.DirectorySeparatorChar)));

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

/// <summary>
/// The same contract against S3, through MinIO — built from configuration the way
/// capture builds it, holding the read-write key capture carries in production.
/// </summary>
[Collection(MinioCollection.Name)]
public sealed class S3ArchiveWriterTests(MinioFixture minio) : ArchiveWriterContract
{
    private string _bucket = "";

    protected override async Task<IArchiveWriter> CreateWriterAsync()
    {
        _bucket = await minio.CreateSeededBucketAsync();
        return ArchiveStoreFactory.CreateWriter(minio.ReadWriteConfiguration(_bucket));
    }

    protected override Task<byte[]> ReadBytesAsync(string key) => minio.ReadBytesAsync(_bucket, key);

    [Fact]
    public async Task TheKeyCaptureSyncsWith_CannotTouchAnUnrelatedBucket()
    {
        // The write path is proven above; this pins down its blast radius. A droplet
        // compromise must not reach buckets this project does not own.
        var unrelated = await minio.CreateUnrelatedBucketAsync();
        using var capture = minio.CreateClient(MinioFixture.ReadWriteAccessKey, MinioFixture.ReadWriteSecretKey);

        var ex = await Assert.ThrowsAsync<AmazonS3Exception>(() => capture.PutObjectAsync(new PutObjectRequest
        {
            BucketName = unrelated,
            Key = "rest/games/20260803T031324Z.json",
            ContentBody = "{}",
        }));
        Assert.Equal("AccessDenied", ex.ErrorCode);
    }
}
