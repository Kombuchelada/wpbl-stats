using System.Text.Json;
using WpblStats.Core.Domain;
using WpblStats.Core.Presto;

namespace WpblStats.Tests.Harness;

/// <summary>
/// Discovers archived boxscore payloads for the seam-2 reconciliation suite: every
/// checked-in fixture always, plus a raw archive when one is at hand — the gitignored
/// <c>archive/</c> beside the checkout, or whatever <see cref="ArchiveDirectoryVariable"/>
/// names. A hosted runner has neither and covers fixtures only.
/// </summary>
public static class ArchiveBoxscores
{
    /// <summary>
    /// Names an archive root — the directory holding <c>rest/boxscore</c> — for a machine
    /// where the archive is not beside the checkout. On Homelab that is the nightly
    /// mirror of the whole bucket, on another disk (#18).
    /// </summary>
    public const string ArchiveDirectoryVariable = "WPBL_ARCHIVE_DIR";

    /// <summary>
    /// One boxscore snapshot per game to reconcile: every checked-in fixture that
    /// qualifies, plus the <em>last</em> qualifying snapshot of each archived game.
    /// Qualifying means final and carrying play-by-play — a snapshot's lines move with
    /// every play, so it is only guaranteed self-consistent once the game is over.
    /// </summary>
    public static TheoryData<string> FinalSnapshotPaths()
    {
        var data = new TheoryData<string>();
        foreach (var path in Fixtures().Where(Reconcilable))
            data.Add(path);

        var games = 0;
        foreach (var game in NewestFirstByGame(ArchivedSnapshots()))
            if (game.FirstOrDefault(ReconcilableIfReadable) is { } newest)
            {
                data.Add(newest);
                games++;
            }

        Assert.NotEmpty(data);

        // An archive that is named and present but yields no game is the silent-green
        // outcome this suite exists to rule out — an empty mirror, a layout change, a
        // pull that wrote nothing. Only assert it when an archive was asked for by name:
        // a hosted runner legitimately has none.
        if (Environment.GetEnvironmentVariable(ArchiveDirectoryVariable) is { Length: > 0 })
            Assert.True(games > 0,
                $"{ArchiveDirectoryVariable} names an archive that holds no reconcilable game");

        return data;
    }

    public static BoxscorePayload Load(string path) => BoxscorePayload.Parse(File.ReadAllText(path));

    /// <summary>
    /// The archive's snapshots grouped by game, newest snapshot first inside each group.
    /// A game is a directory and a snapshot is the capture timestamp in its filename,
    /// which sorts lexicographically because it is ISO 8601 and always UTC.
    /// </summary>
    internal static IEnumerable<string[]> NewestFirstByGame(IEnumerable<string> paths) =>
        paths
            .GroupBy(Path.GetDirectoryName)
            .Select(game => game.OrderByDescending(Path.GetFileName, StringComparer.Ordinal).ToArray());

    /// <summary>
    /// Why only the newest: a final boxscore settles in stages over the minutes after the
    /// game — a relief appearance missing entirely, then present with no player id, then
    /// whole — and every snapshot taken inside that window carries the error (api-recon
    /// caveat 30). Those are not parser bugs and there is nothing to fix in them;
    /// reconciling all of them would gate every release on mistakes the provider has
    /// already withdrawn. The last snapshot is also what production reads (ADR-0006), so
    /// it is what a release gate should be asserting on.
    /// </summary>
    private static bool Reconcilable(string path)
    {
        var payload = BoxscorePayload.Parse(File.ReadAllText(path));
        return !payload.IsEmptyShell && GameStatus.IsFinal(payload.GameStatus) && payload.Plays.Count > 0;
    }

    /// <summary>
    /// <see cref="Reconcilable"/> for a file nobody committed. An archive is written by
    /// two processes that do not stop for this suite — capture, and the nightly
    /// <c>rclone copy</c> — so a half-written or zero-byte snapshot is an ordinary
    /// occurrence rather than a corrupt archive. Left to throw it would take out every
    /// test in the class from inside the <c>MemberData</c> source, with a JSON exception
    /// that names no file; the newest-first walk makes the file most likely to be in
    /// flight the very first one opened. So an unreadable snapshot is passed over, and
    /// the next-newest is reconciled instead — an older snapshot that fails is a red
    /// test with a path in it, which is a diagnosis rather than a puzzle.
    /// </summary>
    private static bool ReconcilableIfReadable(string path)
    {
        try
        {
            return Reconcilable(path);
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            return false;
        }
    }

    private static IEnumerable<string> Fixtures() =>
        Directory
            .EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "boxscore-*.json")
            .Where(f => !Path.GetFileName(f).StartsWith("boxscore-corrupted", StringComparison.Ordinal));

    private static IEnumerable<string> ArchivedSnapshots()
    {
        var archive = BoxscoreDirectory(
            Environment.GetEnvironmentVariable(ArchiveDirectoryVariable),
            Repository.Root());

        return archive is null ? [] : Directory.EnumerateFiles(archive, "*.json", SearchOption.AllDirectories);
    }

    /// <summary>
    /// The boxscore directory to read, or null when there is no archive to read — which
    /// is the ordinary hosted-runner case and not an error. An archive named outright and
    /// then missing <em>is</em> an error: an unmounted disk or a moved path would
    /// otherwise leave the suite running the handful of committed fixtures and reporting
    /// green, which is the one outcome this job exists to rule out.
    /// </summary>
    internal static string? BoxscoreDirectory(string? configuredRoot, string repositoryRoot)
    {
        if (string.IsNullOrWhiteSpace(configuredRoot))
        {
            var beside = Path.Combine(repositoryRoot, "archive", "rest", "boxscore");
            return Directory.Exists(beside) ? beside : null;
        }

        var boxscores = Path.Combine(configuredRoot.Trim(), "rest", "boxscore");
        return Directory.Exists(boxscores)
            ? boxscores
            : throw new DirectoryNotFoundException(
                $"{ArchiveDirectoryVariable} names '{configuredRoot.Trim()}', but '{boxscores}' does not exist — "
                + "is the disk holding the archive mounted?");
    }
}
