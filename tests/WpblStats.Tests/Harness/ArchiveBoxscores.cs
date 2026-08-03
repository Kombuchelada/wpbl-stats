using WpblStats.Core.Domain;
using WpblStats.Core.Presto;

namespace WpblStats.Tests.Harness;

/// <summary>
/// Discovers archived boxscore payloads for the seam-2 reconciliation suite: every
/// checked-in fixture always, plus the full local raw archive when it is present (it is
/// gitignored, so CI covers fixtures only).
/// </summary>
public static class ArchiveBoxscores
{
    /// <summary>
    /// Paths of every discovered final-game boxscore snapshot that carries play-by-play.
    /// Non-final snapshots are excluded: their lines move with every play, so a snapshot
    /// is only guaranteed self-consistent once the game is final.
    /// </summary>
    public static TheoryData<string> FinalSnapshotPaths()
    {
        var data = new TheoryData<string>();
        foreach (var path in AllSnapshotPaths())
        {
            var payload = BoxscorePayload.Parse(File.ReadAllText(path));
            if (!payload.IsEmptyShell && GameStatus.IsFinal(payload.GameStatus) && payload.Plays.Count > 0)
                data.Add(path);
        }

        Assert.NotEmpty(data);
        return data;
    }

    public static BoxscorePayload Load(string path) => BoxscorePayload.Parse(File.ReadAllText(path));

    private static IEnumerable<string> AllSnapshotPaths()
    {
        var fixtures = Directory
            .EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "boxscore-*.json")
            .Where(f => !Path.GetFileName(f).StartsWith("boxscore-corrupted", StringComparison.Ordinal));

        var archive = LocalArchiveDirectory();
        var archived = archive is null
            ? []
            : Directory.EnumerateFiles(archive, "*.json", SearchOption.AllDirectories);

        return fixtures.Concat(archived);
    }

    /// <summary>The repo's archive/rest/boxscore directory, or null when absent (CI).</summary>
    private static string? LocalArchiveDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WpblStats.slnx")))
            {
                var boxscores = Path.Combine(dir.FullName, "archive", "rest", "boxscore");
                return Directory.Exists(boxscores) ? boxscores : null;
            }
        }

        return null;
    }
}
