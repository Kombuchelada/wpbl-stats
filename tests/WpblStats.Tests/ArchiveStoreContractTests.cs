using Amazon.S3;
using Amazon.S3.Model;
using WpblStats.Core.Archive;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The archive-store contract (issue #35): every <see cref="IArchiveStore"/>
/// implementation must list keys under a prefix in lexicographic order, read objects
/// back verbatim, and fail reads of missing objects the same way. Implementations
/// subclass this and provide a seeded store.
/// </summary>
public abstract class ArchiveStoreContract
{
    /// <summary>Creates a store holding exactly the given objects.</summary>
    protected abstract Task<IArchiveStore> CreateStoreAsync(params (string Key, string Content)[] objects);

    [Fact]
    public async Task List_ReturnsKeysUnderThePrefix_InLexicographicOrder()
    {
        var store = await CreateStoreAsync(
            ("rest/boxscore/game1/20260803T025118Z.json", "{}"),
            ("rest/games/20260803T031324Z.json", "{}"),
            ("rest/games/20260802T235959Z.json", "{}"),
            ("ws/game1/frames.jsonl", "{}"));

        Assert.Equal(
            ["rest/games/20260802T235959Z.json", "rest/games/20260803T031324Z.json"],
            await store.ListAsync("rest/games/"));
    }

    [Fact]
    public async Task Read_ReturnsTheObjectsContentVerbatim()
    {
        var store = await CreateStoreAsync(
            ("rest/games/20260803T031324Z.json", """{ "games": [] }"""),
            ("rest/games/20260803T041500Z.json", "other"));

        Assert.Equal("""{ "games": [] }""", await store.ReadAsync("rest/games/20260803T031324Z.json"));
    }

    [Fact]
    public async Task Read_OfAMissingObject_ThrowsFileNotFoundNamingTheKey()
    {
        var store = await CreateStoreAsync(("rest/games/20260803T031324Z.json", "{}"));

        var ex = await Assert.ThrowsAsync<FileNotFoundException>(
            () => store.ReadAsync("rest/games/no-such-object.json"));
        Assert.Equal("rest/games/no-such-object.json", ex.FileName);
    }

    [Fact]
    public async Task List_OfAPrefixWithNoObjects_IsEmptyRatherThanAnError()
    {
        // Ingest polls rest/boxscore/ before the first boxscore is ever captured;
        // an absent prefix is an ordinary empty result, exactly as on S3.
        var store = await CreateStoreAsync(("rest/games/20260803T031324Z.json", "{}"));

        Assert.Empty(await store.ListAsync("rest/boxscore/"));
    }
}

public sealed class FilesystemArchiveStoreTests : ArchiveStoreContract, IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("wpbl-archive-store-").FullName;

    protected override async Task<IArchiveStore> CreateStoreAsync(params (string Key, string Content)[] objects)
    {
        await LocalArchive.SeedAsync(_root, objects);
        return new FilesystemArchiveStore(_root);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

/// <summary>
/// The same contract against S3 — MinIO standing in for the Spaces bucket (issue #38).
/// The store under test is built the way the app builds it, from configuration, holding
/// the read-only key ingest will carry in production.
/// </summary>
[Collection(MinioCollection.Name)]
public sealed class S3ArchiveStoreTests(MinioFixture minio) : ArchiveStoreContract
{
    protected override async Task<IArchiveStore> CreateStoreAsync(params (string Key, string Content)[] objects)
    {
        var bucket = await minio.CreateSeededBucketAsync(objects);
        return ArchiveStoreFactory.Create(minio.ReadOnlyConfiguration(bucket));
    }

    [Fact]
    public async Task ListsEveryObjectUnderThePrefix_PastOnePageOfResults()
    {
        // S3 pages at 1000 keys; a season's worth of boxscore snapshots passes that long
        // before anyone notices, so the store must follow the continuation token.
        var objects = Enumerable.Range(0, 1100)
            .Select(i => ($"rest/boxscore/game1/2026{i:D8}Z.json", "{}"))
            .ToArray();
        var store = await CreateStoreAsync(objects);

        var keys = await store.ListAsync("rest/boxscore/");

        Assert.Equal(objects.Select(o => o.Item1).Order(StringComparer.Ordinal), keys);
    }

    [Fact]
    public async Task TheKeyTheStoreReadsWith_CannotWriteToTheBucket()
    {
        // The read path is proven above on this key; this pins down what it is — a
        // compromised web process must not be able to corrupt the Archive.
        var bucket = await minio.CreateSeededBucketAsync(("rest/games/20260803T031324Z.json", "{}"));
        using var readOnly = minio.CreateClient(MinioFixture.ReadOnlyAccessKey, MinioFixture.ReadOnlySecretKey);

        var ex = await Assert.ThrowsAsync<AmazonS3Exception>(() => readOnly.PutObjectAsync(new PutObjectRequest
        {
            BucketName = bucket,
            Key = "rest/games/20260803T041500Z.json",
            ContentBody = "{}",
        }));
        Assert.Equal("AccessDenied", ex.ErrorCode);
    }
}
