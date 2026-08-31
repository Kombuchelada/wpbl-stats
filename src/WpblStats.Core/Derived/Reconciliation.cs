using WpblStats.Core.Domain;
using WpblStats.Core.Presto;

namespace WpblStats.Core.Derived;

/// <summary>
/// Proves a game's play-by-play-derived stat lines against the official boxscore
/// totals. Any discrepancy — including anything the derivation itself could not
/// interpret — means a derived line is not proved, and an unproved line does not publish:
/// the league's own figure publishes in its place (ADR-0011). A rebuilt number never
/// publishes unproved.
///
/// Every discrepancy is raised against a <see cref="Subject"/>, and that is what decides
/// how many lines fall back. One that names a player takes only her batting or her pitching
/// for this game; one that names the game — a clause the derivation could not read, a
/// stat line with no id to key on, a team total that will not add up — means the narrative
/// itself was not understood, and no line in the game is trustworthy (#80), so the whole
/// game publishes the league's.
/// </summary>
public static class Reconciliation
{
    public static ReconciliationReport Reconcile(BoxscorePayload payload)
    {
        var (derived, reattributions) = SubstitutedBatters.Settle(payload, GameDerivation.Derive(payload));
        var discrepancies = derived.Problems.Select(Discrepancy.ForGame).ToList();

        foreach (var team in new[] { payload.AwayTeam!, payload.HomeTeam! })
        {
            // Nothing to key a line on, so this one is about the whole game.
            foreach (var name in team.UnidentifiedPlayers)
                discrepancies.Add(
                    Discrepancy.ForGame($"Boxscore player '{name}' carries a stat line but no id"));

            var totals = derived.Teams.Single(t => t.TeamProviderId == team.TeamId);
            CompareTeam(team, totals, discrepancies);
            CompareBatting(team, derived, discrepancies);
            ComparePitching(team, derived, discrepancies);
        }

        return new ReconciliationReport
        {
            Derived = derived,
            Discrepancies = discrepancies,
            Reattributions = reattributions,
        };
    }

    private static void CompareTeam(BoxscoreTeam team, DerivedTeamTotals derived, List<Discrepancy> discrepancies)
    {
        // A team total that disagrees is nobody's line in particular: the runs are in the
        // game and we cannot say which player's reconstruction lost them.
        var subject = Subject.Game($"{team.Name} team totals");
        Compare(discrepancies, subject, "R", derived.Runs, team.Runs);
        Compare(discrepancies, subject, "H", derived.Hits, team.Hits);
    }

    private static void CompareBatting(BoxscoreTeam team, DerivedGame derived, List<Discrepancy> discrepancies)
    {
        var derivedById = derived.Batting
            .Where(b => b.TeamProviderId == team.TeamId && b.PlayerProviderId.Length > 0)
            .ToDictionary(b => b.PlayerProviderId);

        foreach (var player in team.Players)
        {
            var official = player.Batting;
            var line = derivedById.GetValueOrDefault(player.PlayerId);
            if (official is null && line is null)
                continue;

            // A missing side reads as all zeros: the official line omits zero-valued
            // keys, and a player with no plate appearances derives no line.
            var subject = Subject.Player(player.PlayerId, StatFamily.Batting, $"{player.Name} ({player.PlayerId}) batting");
            Compare(discrepancies, subject, "AB", line?.AtBats ?? 0, official?.AtBats ?? 0);
            Compare(discrepancies, subject, "R", line?.Runs ?? 0, official?.Runs ?? 0);
            Compare(discrepancies, subject, "H", line?.Hits ?? 0, official?.Hits ?? 0);
            Compare(discrepancies, subject, "RBI", line?.RunsBattedIn ?? 0, official?.RunsBattedIn ?? 0);
            Compare(discrepancies, subject, "BB", line?.Walks ?? 0, official?.Walks ?? 0);
            Compare(discrepancies, subject, "SO", line?.Strikeouts ?? 0, official?.Strikeouts ?? 0);
            Compare(discrepancies, subject, "2B", line?.Doubles ?? 0, official?.Doubles ?? 0);
            Compare(discrepancies, subject, "3B", line?.Triples ?? 0, official?.Triples ?? 0);
            Compare(discrepancies, subject, "HR", line?.HomeRuns ?? 0, official?.HomeRuns ?? 0);
            Compare(discrepancies, subject, "HBP", line?.HitByPitch ?? 0, official?.HitByPitch ?? 0);
            Compare(discrepancies, subject, "SB", line?.StolenBases ?? 0, official?.StolenBases ?? 0);
            Compare(discrepancies, subject, "CS", line?.CaughtStealing ?? 0, official?.CaughtStealing ?? 0);
            Compare(discrepancies, subject, "SF", line?.SacrificeFlies ?? 0, official?.SacrificeFlies ?? 0);
            Compare(discrepancies, subject, "SH", line?.SacrificeHits ?? 0, official?.SacrificeHits ?? 0);
        }

        // Game-scoped for all that it names somebody: an orphan is a player the boxscore
        // does not list at all, so we have credited a game to someone who was not in it
        // and every line around her is suspect. There is also nothing to fall back to for
        // her — a fallback line is the official line standing where a derived one should
        // be, and an orphan has no official line — so refusing hers alone would be the
        // silent hole this change exists to avoid (ADR-0011: such a game can be blocking
        // the release gate with every figure it publishes still proved).
        foreach (var orphan in derivedById.Values.Where(b => team.Players.All(p => p.PlayerId != b.PlayerProviderId)))
            discrepancies.Add(Discrepancy.ForGame(
                $"{orphan.PlayerName} has derived batting stats but no boxscore entry"));
    }

    private static void ComparePitching(BoxscoreTeam team, DerivedGame derived, List<Discrepancy> discrepancies)
    {
        var derivedById = derived.Pitching
            .Where(p => p.TeamProviderId == team.TeamId && p.PlayerProviderId.Length > 0)
            .ToDictionary(p => p.PlayerProviderId);

        foreach (var player in team.Players)
        {
            var official = player.Pitching;
            var line = derivedById.GetValueOrDefault(player.PlayerId);
            if (official is null && line is null)
                continue;

            var subject = Subject.Player(player.PlayerId, StatFamily.Pitching, $"{player.Name} ({player.PlayerId}) pitching");
            Compare(discrepancies, subject, "outs", line?.Outs ?? 0, Innings.ToOuts(official?.InningsPitched ?? ""));
            Compare(discrepancies, subject, "BF", line?.BattersFaced ?? 0, official?.BattersFaced ?? 0);
            Compare(discrepancies, subject, "H", line?.Hits ?? 0, official?.Hits ?? 0);
            Compare(discrepancies, subject, "R", line?.Runs ?? 0, official?.Runs ?? 0);
            Compare(discrepancies, subject, "ER", line?.EarnedRuns ?? 0, official?.EarnedRuns ?? 0);
            Compare(discrepancies, subject, "BB", line?.Walks ?? 0, official?.Walks ?? 0);
            Compare(discrepancies, subject, "SO", line?.Strikeouts ?? 0, official?.Strikeouts ?? 0);
            Compare(discrepancies, subject, "HBP", line?.HitByPitch ?? 0, official?.HitByPitch ?? 0);
            Compare(discrepancies, subject, "HR", line?.HomeRuns ?? 0, official?.HomeRuns ?? 0);
        }

        // Game-scoped, for the reasons given on its batting counterpart above.
        foreach (var orphan in derivedById.Values.Where(p => team.Players.All(pl => pl.PlayerId != p.PlayerProviderId)))
            discrepancies.Add(Discrepancy.ForGame(
                $"{orphan.PlayerName} has derived pitching stats but no boxscore entry"));
    }

    private static void Compare(
        List<Discrepancy> discrepancies, Subject subject, string stat, int derived, int official)
    {
        if (derived != official)
            discrepancies.Add(subject.Describe($"{stat} — derived {derived}, boxscore {official}"));
    }

    /// <summary>
    /// Who a comparison is about, and how it reads once it fails. Building the sentence
    /// and deciding the scope in one place is what stops the two drifting apart — the
    /// operator's line at <c>/quarantine</c> and the rule that withholds a stat line are
    /// then the same statement said twice.
    /// </summary>
    private readonly record struct Subject(string PlayerProviderId, StatFamily? Family, string Label)
    {
        public static Subject Game(string label) => new("", null, label);

        public static Subject Player(string playerProviderId, StatFamily family, string label) =>
            new(playerProviderId, family, label);

        public Discrepancy Describe(string detail) => Family is { } family
            ? Discrepancy.ForPlayer($"{Label} {detail}", PlayerProviderId, family)
            : Discrepancy.ForGame($"{Label} {detail}");
    }
}

/// <summary>The two kinds of stat line a player can have in a game.</summary>
public enum StatFamily
{
    Batting,
    Pitching,
}

/// <summary>
/// One way a game failed to reconcile, and who it is about. The prose is the operator's —
/// it is what <c>/quarantine</c> lists and what the game stores — while the subject is the
/// machine-readable half: which player's line, in which family, may not be published.
/// </summary>
public sealed record Discrepancy
{
    public required string Description { get; init; }

    /// <summary>The player this is about; empty when <see cref="IsGameScoped"/>.</summary>
    public string PlayerProviderId { get; init; } = "";

    /// <summary>
    /// Which of her lines it is about, and the discriminator: a discrepancy with no
    /// family belongs to no one line, which is what makes it the game's.
    /// </summary>
    public StatFamily? Family { get; init; }

    /// <summary>
    /// True when the disagreement is about no single line — the narrative was not
    /// understood, so nothing derived from it can be trusted, not merely one line of it.
    /// </summary>
    public bool IsGameScoped => Family is null;

    public static Discrepancy ForGame(string description) => new() { Description = description };

    public static Discrepancy ForPlayer(string description, string playerProviderId, StatFamily family) =>
        new() { Description = description, PlayerProviderId = playerProviderId, Family = family };

    public override string ToString() => Description;
}

public sealed class ReconciliationReport
{
    public required DerivedGame Derived { get; init; }
    public required IReadOnlyList<Discrepancy> Discrepancies { get; init; }

    /// <summary>
    /// What the official box score decided that the play-by-play could not — one sentence
    /// per plate appearance moved between two players, empty in every ordinary game. A
    /// game that reconciles because of one is disclosed, never silent: see
    /// <see cref="SubstitutedBatters"/> and ADR-0010.
    /// </summary>
    public IReadOnlyList<string> Reattributions { get; init; } = [];

    public bool IsClean => Discrepancies.Count == 0;

    /// <summary>
    /// The derived lines this game is allowed to publish — everything when it reconciles,
    /// null when any discrepancy is game-scoped, and otherwise every line except those the
    /// discrepancies name (#80). The atom is one player's batting or pitching in one game:
    /// a player whose batting disagrees still publishes her pitching, and vice versa.
    /// </summary>
    public DerivedGame? Publishable
    {
        get
        {
            if (IsClean)
                return Derived;
            if (Discrepancies.Any(d => d.IsGameScoped))
                return null;

            var unproved = Discrepancies
                .Select(d => (d.PlayerProviderId, d.Family))
                .ToHashSet();

            return new DerivedGame
            {
                Batting = Derived.Batting
                    .Where(b => !unproved.Contains((b.PlayerProviderId, StatFamily.Batting)))
                    .ToList(),
                Pitching = Derived.Pitching
                    .Where(p => !unproved.Contains((p.PlayerProviderId, StatFamily.Pitching)))
                    .ToList(),

                // Carried unchanged: both are properties of the whole game, and reaching
                // this line means nothing game-scoped went wrong with it.
                Teams = Derived.Teams,
                Problems = Derived.Problems,
            };
        }
    }
}
