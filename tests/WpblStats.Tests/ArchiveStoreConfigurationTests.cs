using Microsoft.Extensions.Configuration;
using WpblStats.Core.Archive;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// Store selection comes from configuration (issue #38): the same build reads a local
/// archive directory in development and the Spaces bucket in production, with nothing
/// but settings between them.
/// </summary>
public sealed class ArchiveStoreConfigurationTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("wpbl-archive-config-").FullName;

    [Fact]
    public async Task WithNoStoreConfigured_ReadsTheLocalArchiveDirectory()
    {
        await LocalArchive.SeedAsync(_root, ("rest/games/20260803T031324Z.json", """{ "games": [] }"""));

        var store = ArchiveStoreFactory.Create(Configuration(("Archive:Root", _root)));

        Assert.Equal(["rest/games/20260803T031324Z.json"], await store.ListAsync("rest/games/"));
        Assert.Equal("""{ "games": [] }""", await store.ReadAsync("rest/games/20260803T031324Z.json"));
    }

    [Fact]
    public async Task WithTheFilesystemStoreNamedExplicitly_ReadsTheLocalArchiveDirectory()
    {
        await LocalArchive.SeedAsync(_root, ("rest/games/20260803T031324Z.json", "{}"));

        var store = ArchiveStoreFactory.Create(
            Configuration(("Archive:Store", "filesystem"), ("Archive:Root", _root)));

        Assert.Equal(["rest/games/20260803T031324Z.json"], await store.ListAsync("rest/games/"));
    }

    [Fact]
    public void WithAnUnknownStore_FailsNamingWhatWasConfigured()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => ArchiveStoreFactory.Create(Configuration(("Archive:Store", "gopher"))));

        Assert.Contains("gopher", ex.Message);
    }

    [Theory]
    [InlineData("Archive:Bucket")]
    [InlineData("Archive:ServiceUrl")]
    // Spaces signs regionally, so a defaulted region would be a deploy-day failure.
    [InlineData("Archive:Region")]
    [InlineData("Archive:AccessKey")]
    [InlineData("Archive:SecretKey")]
    public void WithTheS3StoreMissingASetting_FailsNamingTheMissingSetting(string missing)
    {
        // A misconfigured deploy should say which setting it wants, not fail later with
        // an SDK error about a null bucket.
        (string Key, string Value)[] settings =
        [
            ("Archive:Store", "s3"),
            ("Archive:Bucket", "wpbl-archive"),
            ("Archive:ServiceUrl", "https://nyc3.digitaloceanspaces.com"),
            ("Archive:Region", "nyc3"),
            ("Archive:AccessKey", "key"),
            ("Archive:SecretKey", "secret"),
        ];

        var ex = Assert.Throws<InvalidOperationException>(() => ArchiveStoreFactory.Create(
            Configuration(settings.Where(setting => setting.Key != missing).ToArray())));

        Assert.Contains(missing, ex.Message);
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => (string?)s.Value))
            .Build();

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
