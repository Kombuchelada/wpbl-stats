using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WpblStats.Capture;

namespace WpblStats.Tests.Harness;

/// <summary>
/// The real capture service, running against a <see cref="FakePresto"/>: its own working
/// copy on disk, its own stand-in for the Archive bucket, and the intervals wound right
/// down so a cycle is a moment rather than a minute. Tests assert on what lands in those
/// two directories — the bytes are the behaviour.
/// </summary>
public sealed class CaptureHarness : IAsyncDisposable
{
    private readonly IHost _host;

    /// <summary>
    /// Whether this harness created the working copy, and so may delete it. A harness
    /// handed someone else's is borrowing it while that owner is still capturing into it.
    /// </summary>
    private readonly bool _ownsWorkingCopy;

    private CaptureHarness(IHost host, string workingCopy, bool ownsWorkingCopy, string bucket)
    {
        _host = host;
        WorkingCopy = workingCopy;
        _ownsWorkingCopy = ownsWorkingCopy;
        Bucket = bucket;
    }

    /// <summary>Where capture writes first — droplet disk, in production.</summary>
    public string WorkingCopy { get; }

    /// <summary>Where the sync pushes to. A filesystem archive store stands in for the
    /// Spaces bucket; the S3 implementation has its own contract tests.</summary>
    public string Bucket { get; }

    public static async Task<CaptureHarness> StartAsync(
        FakePresto presto,
        Action<Dictionary<string, string?>>? configure = null,
        Action<IServiceCollection>? configureServices = null,
        string? workingCopy = null)
    {
        var harness = Build(presto, configure, configureServices, workingCopy);
        await harness._host.StartAsync();
        return harness;
    }

    /// <summary>Builds a capture host without starting it — for tests about what
    /// starting does.</summary>
    public static CaptureHarness Build(
        FakePresto presto,
        Action<Dictionary<string, string?>>? configure = null,
        Action<IServiceCollection>? configureServices = null,
        string? workingCopy = null)
    {
        var ownsWorkingCopy = workingCopy is null;
        workingCopy ??= Directory.CreateTempSubdirectory("wpbl-capture-").FullName;
        var bucket = Directory.CreateTempSubdirectory("wpbl-bucket-").FullName;

        var settings = new Dictionary<string, string?>
        {
            ["Capture:BaseUrl"] = presto.BaseUrl,
            ["Capture:WebSocketUrl"] = presto.WebSocketUrl,
            ["Capture:WorkingCopy"] = workingCopy,
            // The league's site is a second host in production; point it at the fake so
            // no test can reach the real one, and run it on the same wound-down clock.
            ["Capture:LeagueSiteUrl"] = presto.BaseUrl,
            ["Capture:PlayerDirectoryHours"] = "0.0001",
            ["Capture:PollSeconds"] = "0.2",
            ["Capture:SnapshotSeconds"] = "0.5",
            ["Capture:ReconciliationSnapshotSeconds"] = "0.5",
            ["Capture:SyncSeconds"] = "0.2",
            ["Capture:LiveSyncSeconds"] = "1",
            ["Capture:ReconnectSeconds"] = "0.05",
            ["Capture:MaxReconnectSeconds"] = "0.2",
            ["Archive:Store"] = "filesystem",
            ["Archive:Root"] = bucket,
        };
        configure?.Invoke(settings);

        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        // Before AddFeedCapture, so a registration a test makes here wins over the
        // service's own TryAdd — that is how a failing writer gets in.
        configureServices?.Invoke(builder.Services);
        builder.Services.AddFeedCapture(builder.Configuration);

        return new CaptureHarness(builder.Build(), workingCopy, ownsWorkingCopy, bucket);
    }

    public Task StartAsync() => _host.StartAsync();

    /// <summary>Waits for a condition capture reaches on its own clock, or fails after 30 seconds.</summary>
    public static async Task WaitForAsync(Func<bool> condition, string description)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}");
            await Task.Delay(50);
        }
    }

    /// <summary>
    /// Every object key in a directory, in the store's ordinal key order — using the same
    /// definition of "object" the working copy itself uses.
    /// <para>
    /// The <c>.part</c> exclusion is load-bearing rather than tidiness. Snapshots are
    /// written write-then-rename (<c>FilesystemArchiveStore.WriteAsync</c>), so a test
    /// that counts keys while capture is mid-write can see a half-written file and count
    /// it as arrived. That window is invisible on a fast disk and wide on a CI runner,
    /// which is exactly the shape of failure that reads as flakiness and isn't.
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> Keys(string root) =>
        [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(key => !key.Contains("/.") && !key.StartsWith('.'))
            .Where(key => !key.EndsWith(".part", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)];

    /// <summary>Waits until a key exists under the prefix, and returns its bytes.</summary>
    public static async Task<byte[]> WaitForObjectAsync(string root, string prefix)
    {
        string? key = null;
        await WaitForAsync(
            () => (key = Keys(root).FirstOrDefault(k => k.StartsWith(prefix, StringComparison.Ordinal))) is not null,
            $"an object under {prefix} in {root}");
        return await File.ReadAllBytesAsync(Path.Combine(root, key!.Replace('/', Path.DirectorySeparatorChar)));
    }

    /// <summary>The lines of a game's frame log, as they stand right now.</summary>
    public IReadOnlyList<string> FrameLog(string gameId)
    {
        var directory = Path.Combine(WorkingCopy, "ws", gameId);
        if (!Directory.Exists(directory))
            return [];

        // One log per UTC day; a test never spans two, but reading them in order costs
        // nothing and beats a midnight-only failure.
        return [.. Directory.EnumerateFiles(directory, "*.jsonl")
            .Order(StringComparer.Ordinal)
            .SelectMany(path => ReadSharedLines(path))];
    }

    private static IEnumerable<string> ReadSharedLines(string path)
    {
        // Capture holds the log open and is appending to it as the test reads.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(file);
        while (reader.ReadLine() is { } line)
            if (line.Length > 0)
                yield return line;
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync();
        _host.Dispose();

        // Two harnesses can share a working copy — that is how a duplicate capture is
        // arranged — and `await using` disposes the borrower first, while the owner is
        // still capturing into it. Deleting it here raced those writes: a recursive
        // delete enumerates the tree and then removes the root, so a snapshot landing in
        // between failed the teardown with "Directory not empty". Only the owner deletes,
        // and it leaves last.
        var directories = _ownsWorkingCopy ? new[] { WorkingCopy, Bucket } : [Bucket];
        foreach (var directory in directories)
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
    }
}
