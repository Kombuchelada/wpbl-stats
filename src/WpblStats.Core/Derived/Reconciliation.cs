using WpblStats.Core.Domain;
using WpblStats.Core.Presto;

namespace WpblStats.Core.Derived;

/// <summary>
/// Proves a game's play-by-play-derived stat lines against the official boxscore
/// totals. Any discrepancy — including anything the derivation itself could not
/// interpret — means the game must be quarantined: excluded from aggregates and listed
/// for the operator. A wrong number never publishes silently.
/// </summary>
public static class Reconciliation
{
    public static ReconciliationReport Reconcile(BoxscorePayload payload)
    {
        var derived = GameDerivation.Derive(payload);
        var discrepancies = new List<string>(derived.Problems);

        foreach (var team in new[] { payload.AwayTeam!, payload.HomeTeam! })
        {
            foreach (var name in team.UnidentifiedPlayers)
                discrepancies.Add($"Boxscore player '{name}' carries a stat line but no id");

            var totals = derived.Teams.Single(t => t.TeamProviderId == team.TeamId);
            CompareTeam(team, totals, discrepancies);
            CompareBatting(team, derived, discrepancies);
            ComparePitching(team, derived, discrepancies);
        }

        return new ReconciliationReport { Derived = derived, Discrepancies = discrepancies };
    }

    private static void CompareTeam(BoxscoreTeam team, DerivedTeamTotals derived, List<string> discrepancies)
    {
        Compare(discrepancies, $"{team.Name} team totals", "R", derived.Runs, team.Runs);
        Compare(discrepancies, $"{team.Name} team totals", "H", derived.Hits, team.Hits);
    }

    private static void CompareBatting(BoxscoreTeam team, DerivedGame derived, List<string> discrepancies)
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
            var subject = $"{player.Name} ({player.PlayerId}) batting";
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

        foreach (var orphan in derivedById.Values.Where(b => team.Players.All(p => p.PlayerId != b.PlayerProviderId)))
            discrepancies.Add($"{orphan.PlayerName} has derived batting stats but no boxscore entry");
    }

    private static void ComparePitching(BoxscoreTeam team, DerivedGame derived, List<string> discrepancies)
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

            var subject = $"{player.Name} ({player.PlayerId}) pitching";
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

        foreach (var orphan in derivedById.Values.Where(p => team.Players.All(pl => pl.PlayerId != p.PlayerProviderId)))
            discrepancies.Add($"{orphan.PlayerName} has derived pitching stats but no boxscore entry");
    }

    private static void Compare(List<string> discrepancies, string subject, string stat, int derived, int official)
    {
        if (derived != official)
            discrepancies.Add($"{subject} {stat} — derived {derived}, boxscore {official}");
    }
}

public sealed class ReconciliationReport
{
    public required DerivedGame Derived { get; init; }
    public required IReadOnlyList<string> Discrepancies { get; init; }
    public bool IsClean => Discrepancies.Count == 0;
}
