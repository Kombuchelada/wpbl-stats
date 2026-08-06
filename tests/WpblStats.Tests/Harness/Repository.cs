namespace WpblStats.Tests.Harness;

/// <summary>
/// The checkout these tests are running out of, found by the solution file. Tests that
/// assert on repository files rather than on behaviour — the policy suites, the archive
/// fixtures — all need it, and all need the same walk up from the test binary.
/// </summary>
public static class Repository
{
    public static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "WpblStats.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("no repository root above " + AppContext.BaseDirectory);
    }
}
