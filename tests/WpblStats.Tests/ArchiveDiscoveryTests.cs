using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// Where the reconciliation suite looks for archived boxscores. On a developer's machine
/// that is the gitignored <c>archive/</c> beside the checkout; on Homelab it is the
/// nightly mirror of the whole bucket, which lives on another disk entirely and is named
/// by <c>WPBL_ARCHIVE_DIR</c> (#18, #51).
/// </summary>
public sealed class ArchiveDiscoveryTests
{
    [Fact]
    public void WithNoArchiveNamed_ItLooksBesideTheCheckout()
    {
        var root = Directory.CreateTempSubdirectory("wpbl-discovery-").FullName;
        var expected = Directory.CreateDirectory(Path.Combine(root, "archive", "rest", "boxscore")).FullName;

        Assert.Equal(expected, ArchiveBoxscores.BoxscoreDirectory(configuredRoot: null, repositoryRoot: root));
    }

    [Fact]
    public void WithNoArchiveNamedAndNoneBesideTheCheckout_ThereIsNothingToAdd()
    {
        // The hosted-runner case: fixtures only, and that is not an error.
        var root = Directory.CreateTempSubdirectory("wpbl-discovery-").FullName;

        Assert.Null(ArchiveBoxscores.BoxscoreDirectory(configuredRoot: null, repositoryRoot: root));
    }

    [Fact]
    public void AnArchiveNamedOutright_WinsOverTheOneBesideTheCheckout()
    {
        var root = Directory.CreateTempSubdirectory("wpbl-discovery-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "archive", "rest", "boxscore"));
        var mirror = Directory.CreateTempSubdirectory("wpbl-mirror-").FullName;
        var expected = Directory.CreateDirectory(Path.Combine(mirror, "rest", "boxscore")).FullName;

        Assert.Equal(expected, ArchiveBoxscores.BoxscoreDirectory(mirror, root));
    }

    [Fact]
    public void ArchivedSnapshots_ArriveGroupedByGame_NewestFirst()
    {
        // The archive keeps every snapshot of a game, a couple of hundred of them, in a
        // directory named for the game. What reconciles is the last word the feed had on
        // it — see NewestFirstByGame — so the grouping is by directory and the order
        // inside a group is by the timestamp the filename carries, latest first.
        string[] paths =
        [
            "/a/uqnlzivjhyjg4cj9/20260810T022859.783651Z.json",
            "/a/qik38y6p8336rqzc/20260808T015719.987402Z.json",
            "/a/uqnlzivjhyjg4cj9/20260812T103736.509237Z.json",
            "/a/uqnlzivjhyjg4cj9/20260810T024059.952521Z.json",
        ];

        var games = ArchiveBoxscores.NewestFirstByGame(paths).ToList();

        Assert.Equal(2, games.Count);
        Assert.Equal(
            [
                "/a/uqnlzivjhyjg4cj9/20260812T103736.509237Z.json",
                "/a/uqnlzivjhyjg4cj9/20260810T024059.952521Z.json",
                "/a/uqnlzivjhyjg4cj9/20260810T022859.783651Z.json",
            ],
            games.Single(game => game[0].Contains("uqnlzivjhyjg4cj9")));
    }

    [Fact]
    public void AnArchiveNamedButAbsent_IsAnError_NotSilentlyFewerGames()
    {
        // The one failure worth being loud about. The archive gate (scripts/check.sh) runs
        // this suite over every archived game; an unmounted disk or a moved path would otherwise leave it
        // running the same handful of fixtures and reporting green.
        var root = Directory.CreateTempSubdirectory("wpbl-discovery-").FullName;
        var missing = Path.Combine(root, "not-here");

        var error = Assert.Throws<DirectoryNotFoundException>(
            () => ArchiveBoxscores.BoxscoreDirectory(missing, root));

        Assert.Contains("WPBL_ARCHIVE_DIR", error.Message);
        Assert.Contains(missing, error.Message);
    }
}
