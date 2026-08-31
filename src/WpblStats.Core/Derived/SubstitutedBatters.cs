using System.Text.RegularExpressions;
using WpblStats.Core.Presto;

namespace WpblStats.Core.Derived;

/// <summary>
/// The one thing the official box score is allowed to decide that the play-by-play was
/// supposed to: <b>who</b> a plate appearance belonged to, when the feed went on naming a
/// batter who had been substituted out of her spot (caveat 47, ADR-0010).
///
/// It moves figures between two players and never changes what happened — the events are
/// still every one of them derived from the narrative, and their total is untouched. What
/// the box score supplies is the name on them.
///
/// Deliberately the narrowest rule that reads the two games it was written for. It fires
/// only when a team's batting disagreements are <em>exactly</em> a swap: two players, one
/// over by precisely what the other is under, in every compared category, and the two of
/// them named together in a substitution row of this game's own play-by-play. Anything
/// else — a residue, a third player, a pair the narrative never links — and it does
/// nothing, which leaves the game quarantined as it is today. That is what keeps it from
/// quietly absorbing a misread name, which is the failure it most resembles.
/// </summary>
public static class SubstitutedBatters
{
    /// <summary>
    /// The derived game with any swap the official lines settle applied, and a sentence
    /// per swap for the reader. Returns the game unchanged, and no sentences, in every
    /// case the rule declines.
    /// </summary>
    public static (DerivedGame Derived, IReadOnlyList<string> Reattributions) Settle(
        BoxscorePayload payload, DerivedGame derived)
    {
        var batting = derived.Batting.ToList();
        var notes = new List<string>();

        foreach (var team in new[] { payload.AwayTeam!, payload.HomeTeam! })
            if (SwapFor(payload, team, batting) is { } swap)
            {
                Apply(swap, team, batting);
                notes.Add(Describe(swap));
            }

        return notes.Count == 0
            ? (derived, [])
            : (new DerivedGame
            {
                Batting = batting,
                Pitching = derived.Pitching,
                Teams = derived.Teams,
                Problems = derived.Problems,
            }, notes);
    }

    /// <summary>
    /// One team's batting disagreements read as a swap, or null when they are anything
    /// else. "Anything else" includes the ordinary case of no disagreement at all.
    /// </summary>
    private static Swap? SwapFor(BoxscorePayload payload, BoxscoreTeam team, List<DerivedBattingStats> batting)
    {
        var derivedById = batting
            .Where(b => b.TeamProviderId == team.TeamId && b.PlayerProviderId.Length > 0)
            .ToDictionary(b => b.PlayerProviderId);

        var disagreeing = team.Players
            .Select(player => (player, delta: Delta(derivedById.GetValueOrDefault(player.PlayerId), player.Batting)))
            .Where(x => x.delta.Any(d => d != 0))
            .ToList();

        // A player the box score does not list at all is not a candidate to be credited:
        // that is the orphan reconciliation already treats as a misread name, and it must
        // stay one.
        if (disagreeing.Count != 2)
            return null;

        var over = disagreeing.FirstOrDefault(x => x.delta.All(d => d >= 0));
        var under = disagreeing.FirstOrDefault(x => x.delta.All(d => d <= 0));
        if (over.player is null || under.player is null || over.player == under.player)
            return null;

        // Exactly a swap: what the one has too much of is what the other is short, category
        // by category. A residue anywhere means something else is also wrong in this game,
        // and then nothing here is safe to move.
        if (!over.delta.Select((d, i) => d == -under.delta[i]).All(equal => equal))
            return null;

        // And the narrative has to link them itself. Without this the rule would reconcile
        // any two-player disagreement on the box score's say-so, including one this site
        // caused by reading a name wrong — the case that must stay quarantined.
        return Substitution(payload, over.player.Name, under.player.Name) is { } substitution
            ? new Swap(over.player, under.player, over.delta, substitution)
            : null;
    }

    private static void Apply(Swap swap, BoxscoreTeam team, List<DerivedBattingStats> batting)
    {
        var from = batting.Single(b => b.PlayerProviderId == swap.From.PlayerId);
        var to = batting.FirstOrDefault(b => b.PlayerProviderId == swap.To.PlayerId);
        if (to is null)
        {
            // She has no derived line at all, which is the shape of the whole defect: every
            // trip of hers the feed put under somebody else's name.
            to = new DerivedBattingStats
            {
                TeamProviderId = team.TeamId,
                PlayerProviderId = swap.To.PlayerId,
                PlayerName = swap.To.Name,
            };
            batting.Add(to);
        }

        foreach (var (category, index) in Categories.Select((c, i) => (c, i)))
        {
            category.Add(from, -swap.Delta[index]);
            category.Add(to, swap.Delta[index]);
        }

        // Not compared against anything — the official line has no plate-appearance column
        // — so it is carried rather than proved: a trip that moves takes its appearance
        // with it, or the two lines stop describing the same game.
        var appearances = PlateAppearanceCategories.Sum(c => c.Of(swap.Delta));
        from.PlateAppearances -= appearances;
        to.PlateAppearances += appearances;
    }

    private static string Describe(Swap swap)
    {
        var moved = Categories
            .Select((c, i) => (c.Abbreviation, count: swap.Delta[i]))
            .Where(x => x.count != 0)
            .Select(x => $"{x.count} {x.Abbreviation}");

        return $"{string.Join(", ", moved)} credited to {swap.From.Name} by the play-by-play is "
            + $"credited to {swap.To.Name} here, on the official box score's authority: the feed "
            + $"went on naming {swap.From.Name} after the substitution that announced it — "
            + $"\"{swap.Substitution}\" — and the box score is the league's own word on whose "
            + "trip it was. Nothing about the play itself is changed, only the name on it.";
    }

    private static int[] Delta(DerivedBattingStats? line, BoxscoreBattingLine? official) =>
        Categories.Select(c => c.Of(line) - c.Of(official)).ToArray();

    /// <summary>
    /// The substitution row naming both players, or null when the play-by-play never puts
    /// them in one together. Recognized as a roster move rather than as a sentence with two
    /// names in it: a row with no pitch thrown on it and a <c>for</c> in the middle is the
    /// provider's substitution form (caveat 1), while "X singled; Y scored" names two
    /// players and settles nothing.
    /// </summary>
    private static string? Substitution(BoxscorePayload payload, string over, string under) =>
        payload.Plays
            .Select(p => p.Narrative)
            .FirstOrDefault(narrative =>
                narrative.Contains(" for ", StringComparison.Ordinal)
                && narrative.Contains(over, StringComparison.Ordinal)
                && narrative.Contains(under, StringComparison.Ordinal)
                && !PitchAnnotation.IsMatch(narrative));

    private static readonly Regex PitchAnnotation = new(@"\(\d+-\d+[^)]*\)", RegexOptions.Compiled);

    /// <summary>
    /// The batting categories, in the order the delta vector holds them. It is the list
    /// <c>Reconciliation.CompareBatting</c> proves, and it has to stay that list: a
    /// category compared there and missing here would let a swap through with a residue in
    /// it, and one here and not there would move a figure nothing checks.
    /// </summary>
    private static readonly Category[] Categories =
    [
        new("AB", l => l.AtBats, (l, n) => l.AtBats += n, o => o.AtBats),
        new("R", l => l.Runs, (l, n) => l.Runs += n, o => o.Runs),
        new("H", l => l.Hits, (l, n) => l.Hits += n, o => o.Hits),
        new("2B", l => l.Doubles, (l, n) => l.Doubles += n, o => o.Doubles),
        new("3B", l => l.Triples, (l, n) => l.Triples += n, o => o.Triples),
        new("HR", l => l.HomeRuns, (l, n) => l.HomeRuns += n, o => o.HomeRuns),
        new("RBI", l => l.RunsBattedIn, (l, n) => l.RunsBattedIn += n, o => o.RunsBattedIn),
        new("BB", l => l.Walks, (l, n) => l.Walks += n, o => o.Walks),
        new("SO", l => l.Strikeouts, (l, n) => l.Strikeouts += n, o => o.Strikeouts),
        new("HBP", l => l.HitByPitch, (l, n) => l.HitByPitch += n, o => o.HitByPitch),
        new("SB", l => l.StolenBases, (l, n) => l.StolenBases += n, o => o.StolenBases),
        new("CS", l => l.CaughtStealing, (l, n) => l.CaughtStealing += n, o => o.CaughtStealing),
        new("SF", l => l.SacrificeFlies, (l, n) => l.SacrificeFlies += n, o => o.SacrificeFlies),
        new("SH", l => l.SacrificeHits, (l, n) => l.SacrificeHits += n, o => o.SacrificeHits),
    ];

    /// <summary>
    /// The categories that are each one trip to the plate, which is what a plate appearance
    /// is the count of. A hit is not among them: it is already an at-bat.
    /// </summary>
    private static readonly Category[] PlateAppearanceCategories =
        Categories.Where(c => c.Abbreviation is "AB" or "BB" or "HBP" or "SF" or "SH").ToArray();

    private sealed record Category(
        string Abbreviation,
        Func<DerivedBattingStats, int> Derived,
        Action<DerivedBattingStats, int> Add,
        Func<BoxscoreBattingLine, int> Official)
    {
        /// <summary>A line that does not exist reads as zero, as it does in reconciliation.</summary>
        public int Of(DerivedBattingStats? line) => line is null ? 0 : Derived(line);

        public int Of(BoxscoreBattingLine? official) => official is null ? 0 : Official(official);

        public int Of(int[] delta) => delta[Array.FindIndex(Categories, c => c.Abbreviation == Abbreviation)];
    }

    private sealed record Swap(BoxscorePlayer From, BoxscorePlayer To, int[] Delta, string Substitution);
}
