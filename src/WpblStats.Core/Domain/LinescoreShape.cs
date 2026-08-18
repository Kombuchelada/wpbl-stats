namespace WpblStats.Core.Domain;

/// <summary>
/// The shape of one game's linescore table — how many inning columns it has, and which
/// of its cells hold a number — decided by the play-by-play rather than by the length of
/// the provider's runs-per-inning array.
///
/// The array cannot be trusted for shape. When a game goes final the provider rolls its
/// clock one inning past the last out, growing <c>line[]</c> by a zero inning that nobody
/// batted (docs/api-recon.md caveat 39); the same padding prints a <c>0</c> in the bottom
/// half a winning home team never came out for. Rendered verbatim that is a table saying
/// two things that did not happen. The plays say what was actually batted, so they decide
/// the table's edges; the array keeps deciding every number inside them.
/// </summary>
public sealed class LinescoreShape
{
    /// <summary>
    /// Roster moves and baserunning annotations both arrive typed <c>unknown</c>
    /// (caveat 1), and a rolled-over half-inning is made of nothing else: the provider
    /// files the post-game defensive substitution under the inning after the last one
    /// played. So only a typed event proves anyone came to the plate.
    /// </summary>
    private const string NotABattingEvent = "unknown";

    private readonly Linescore _away;
    private readonly Linescore _home;

    /// <summary>
    /// The half-innings the play-by-play holds a batting event for — or null for a game
    /// with no plays at all, an in-progress game whose stream has not landed yet being
    /// the ordinary case. An absent play-by-play is no evidence that an inning was not
    /// played, so that case defers to the array and the shape it implies, exactly as
    /// before this type existed.
    /// </summary>
    private readonly HashSet<(int Inning, InningHalf Half)>? _batted;

    private LinescoreShape(Linescore away, Linescore home, HashSet<(int, InningHalf)>? batted)
    {
        _away = away;
        _home = home;
        _batted = batted;

        // Innings are contiguous, so the count is simply the last one with anything in
        // it: walking down from the array's own end stops at the first real inning and
        // leaves every rolled-over one above it off the table.
        for (var inning = Math.Max(away.InningRuns.Count, home.InningRuns.Count); inning >= 1; inning--)
        {
            if (Runs(inning, InningHalf.Top) is null && Runs(inning, InningHalf.Bottom) is null)
                continue;

            InningCount = inning;
            break;
        }
    }

    /// <summary>How many inning columns the table has.</summary>
    public int InningCount { get; }

    /// <summary>Reads a game's linescore shape from both sides' lines and its plays.</summary>
    public static LinescoreShape Of(Linescore away, Linescore home, IReadOnlyList<Play> plays) =>
        new(
            away,
            home,
            plays.Count == 0
                ? null
                : plays
                    .Where(p => p.EventType != NotABattingEvent)
                    .Select(p => (p.Inning, p.Half))
                    .ToHashSet());

    /// <summary>
    /// Runs scored in one half-inning, or null for a cell that should be left empty —
    /// a half nobody batted, or one the game has not reached.
    /// </summary>
    public int? Runs(int inning, InningHalf half)
    {
        var line = half == InningHalf.Top ? _away.InningRuns : _home.InningRuns;
        if (inning < 1 || inning > line.Count)
            return null;

        var runs = line[inning - 1];

        // A run cannot have scored in a half nobody batted, so runs on the board settle
        // it against a play stream that does not mention the half. Trimming may never
        // hide a number: that would be a worse lie than the padding it exists to undo.
        return runs > 0 || _batted is null || _batted.Contains((inning, half)) ? runs : null;
    }
}
