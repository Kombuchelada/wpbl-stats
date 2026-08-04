using WpblStats.Core.Archive;

namespace WpblStats.Tests;

/// <summary>
/// The archive-store contract (issue #35): every <see cref="IArchiveStore"/>
/// implementation must list keys under a prefix in lexicographic order, read objects
/// back verbatim, and fail reads of missing objects the same way. Implementations
/// subclass this and provide a seeded store.
/// </summary>
public abstract class ArchiveStoreContract : IDisposable
{
    /// <summary>Creates a store holding exactly the given objects.</summary>
    protected abstract Task<IArchiveStore> CreateStoreAsync(params (string Key, string Content)[] objects);

    public abstract void Dispose();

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

public sealed class FilesystemArchiveStoreTests : ArchiveStoreContract
{
    private readonly string _root = Directory.CreateTempSubdirectory("wpbl-archive-store-").FullName;

    protected override async Task<IArchiveStore> CreateStoreAsync(params (string Key, string Content)[] objects)
    {
        foreach (var (key, content) in objects)
        {
            var path = Path.Combine(_root, key.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content);
        }

        return new FilesystemArchiveStore(_root);
    }

    public override void Dispose() => Directory.Delete(_root, recursive: true);
}
