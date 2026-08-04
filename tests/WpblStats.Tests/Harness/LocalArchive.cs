namespace WpblStats.Tests.Harness;

/// <summary>An archive directory on disk, seeded by store key — the filesystem twin of
/// <see cref="MinioFixture.CreateSeededBucketAsync"/>.</summary>
public static class LocalArchive
{
    public static async Task SeedAsync(string root, params (string Key, string Content)[] objects)
    {
        foreach (var (key, content) in objects)
        {
            var path = Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content);
        }
    }
}
