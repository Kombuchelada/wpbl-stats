using WpblStats.Core.Domain;
using WpblStats.Core.Presto;

namespace WpblStats.Core.Derived;

/// <summary>
/// Resolves, once per game, which record each stat line publishes from: the derivation
/// where <see cref="Reconciliation"/> proved it, and the league's official box score where
/// it could not (ADR-0011). Reconciliation still runs, still classifies and still reports —
/// it no longer decides whether a number reaches a reader.
/// <para>
/// The choice is made here rather than at each read site on purpose. Coalescing per page
/// puts the same fallback in the aggregator, the player game log and the team page, where
/// one site missing it renders a short total with nothing to show for it; resolving it once
/// into <see cref="PublishedBattingLine"/> and <see cref="PublishedPitchingLine"/> leaves the
/// two source tables meaning exactly what their names say.
/// </para>
/// </summary>
public static class PublishedLines
{
    /// <summary>
    /// The lines a final game publishes, in the box score's own player order.
    /// </summary>
    /// <param name="payload">The official box score — the fallback figures, and the list of
    /// who was in the game. Walking it rather than the derived lines is what makes the team
    /// on a row the box score's statement of whose roster she is on, whichever record won,
    /// and it is safe to walk: a derived line for somebody it does not list is an orphan,
    /// which is game-scoped, so <paramref name="proved"/> is null whenever one exists.</param>
    /// <param name="proved">
    /// <see cref="ReconciliationReport.Publishable"/>: every derived line for a clean game,
    /// null when a disagreement named the game rather than a player, and otherwise every
    /// line except the ones the disagreements name. Null means the whole game falls back.
    /// </param>
    public static PublishedGame Choose(BoxscorePayload payload, DerivedGame? proved)
    {
        var provedBatting = (proved?.Batting ?? [])
            .Where(b => b.PlayerProviderId.Length > 0)
            .ToDictionary(b => b.PlayerProviderId);
        var provedPitching = (proved?.Pitching ?? [])
            .Where(p => p.PlayerProviderId.Length > 0)
            .ToDictionary(p => p.PlayerProviderId);

        var batting = new List<PublishedBattingStats>();
        var pitching = new List<PublishedPitchingStats>();

        foreach (var team in new[] { payload.AwayTeam!, payload.HomeTeam! })
        {
            foreach (var player in team.Players)
            {
                if (ChooseBatting(team.TeamId, player, provedBatting.GetValueOrDefault(player.PlayerId)) is { } line)
                    batting.Add(line);
                if (ChoosePitching(team.TeamId, player, provedPitching.GetValueOrDefault(player.PlayerId)) is { } appearance)
                    pitching.Add(appearance);
            }
        }

        return new PublishedGame { Batting = batting, Pitching = pitching };
    }

    /// <summary>
    /// One player's published batting, or null when she has no line to publish — no proved
    /// derivation, and an official line saying she did nothing. That second half is the
    /// gate: a substitute who entered and never completed a plate appearance still gets an
    /// explicitly all-zero official line (api-recon caveat 26), and a row for it would count
    /// as a game played in every season total built from these.
    /// </summary>
    private static PublishedBattingStats? ChooseBatting(
        string teamProviderId, BoxscorePlayer player, DerivedBattingStats? proved)
    {
        if (proved is not null)
            return new PublishedBattingStats
            {
                TeamProviderId = teamProviderId,
                PlayerProviderId = player.PlayerId,
                Source = LineSource.Derived,
                PlateAppearances = proved.PlateAppearances,
                AtBats = proved.AtBats,
                Runs = proved.Runs,
                Hits = proved.Hits,
                Doubles = proved.Doubles,
                Triples = proved.Triples,
                HomeRuns = proved.HomeRuns,
                RunsBattedIn = proved.RunsBattedIn,
                Walks = proved.Walks,
                HitByPitch = proved.HitByPitch,
                Strikeouts = proved.Strikeouts,
                StolenBases = proved.StolenBases,
                CaughtStealing = proved.CaughtStealing,
                SacrificeFlies = proved.SacrificeFlies,
                SacrificeHits = proved.SacrificeHits,
                HitIntoDoublePlays = proved.HitIntoDoublePlays,
            };

        if (player.Batting is not { } official || !DidSomething(official))
            return null;

        return new PublishedBattingStats
        {
            TeamProviderId = teamProviderId,
            PlayerProviderId = player.PlayerId,
            Source = LineSource.League,
            PlateAppearances = PlateAppearances(official),
            AtBats = official.AtBats,
            Runs = official.Runs,
            Hits = official.Hits,
            Doubles = official.Doubles,
            Triples = official.Triples,
            HomeRuns = official.HomeRuns,
            RunsBattedIn = official.RunsBattedIn,
            Walks = official.Walks,
            HitByPitch = official.HitByPitch,
            Strikeouts = official.Strikeouts,
            StolenBases = official.StolenBases,
            CaughtStealing = official.CaughtStealing,
            SacrificeFlies = official.SacrificeFlies,
            SacrificeHits = official.SacrificeHits,
            HitIntoDoublePlays = official.HitIntoDoublePlays,
        };
    }

    /// <summary>
    /// The pitching counterpart. Innings arrive as the provider's thirds-notation string
    /// and <see cref="Innings.ToOuts"/> converts it, which is the only shape difference
    /// between the two records.
    /// </summary>
    private static PublishedPitchingStats? ChoosePitching(
        string teamProviderId, BoxscorePlayer player, DerivedPitchingStats? proved)
    {
        if (proved is not null)
            return new PublishedPitchingStats
            {
                TeamProviderId = teamProviderId,
                PlayerProviderId = player.PlayerId,
                Source = LineSource.Derived,
                Outs = proved.Outs,
                BattersFaced = proved.BattersFaced,
                Hits = proved.Hits,
                Runs = proved.Runs,
                EarnedRuns = proved.EarnedRuns,
                Walks = proved.Walks,
                HitByPitch = proved.HitByPitch,
                Strikeouts = proved.Strikeouts,
                HomeRuns = proved.HomeRuns,
            };

        if (player.Pitching is not { } official)
            return null;

        var outs = Innings.ToOuts(official.InningsPitched);
        if (!DidSomething(official, outs))
            return null;

        return new PublishedPitchingStats
        {
            TeamProviderId = teamProviderId,
            PlayerProviderId = player.PlayerId,
            Source = LineSource.League,
            Outs = outs,
            BattersFaced = official.BattersFaced,
            Hits = official.Hits,
            Runs = official.Runs,
            EarnedRuns = official.EarnedRuns,
            Walks = official.Walks,
            HitByPitch = official.HitByPitch,
            Strikeouts = official.Strikeouts,
            HomeRuns = official.HomeRuns,
        };
    }

    /// <summary>
    /// Plate appearances for a line the league supplied — the one figure with no official
    /// counterpart, so it is reconstructed rather than left blank (ADR-0011). What that sum
    /// is short by, and why it is a footnote rather than a defect, is on
    /// <see cref="PublishedBattingLine.PlateAppearances"/>, which is where a reader holding
    /// a PA that does not add up will be standing.
    /// </summary>
    private static int PlateAppearances(BoxscoreBattingLine official) =>
        official.AtBats + official.Walks + official.HitByPitch
        + official.SacrificeFlies + official.SacrificeHits;

    /// <summary>
    /// Whether an official batting line records anything at all. Doubles, triples and home
    /// runs are left out of the sum because each of them is already a hit; every other
    /// category is in, so a line whose only entry is a hit by pitch or a sacrifice still
    /// counts as an appearance.
    /// <para>
    /// The retired <c>WithheldLines</c> asked the same question of the same rows with six
    /// categories rather than twelve, from before the official line carried the other nine
    /// (issue #137). Six is a subset of these twelve, which is why it found nothing once it
    /// subtracted the published rows (issue #167) and why deleting it changed no figure
    /// (issue #171). <c>PublishedFigureTests</c> keeps that subtraction as an assertion.
    /// </para>
    /// </summary>
    private static bool DidSomething(BoxscoreBattingLine official) =>
        official.AtBats + official.Runs + official.Hits + official.RunsBattedIn
        + official.Walks + official.HitByPitch + official.Strikeouts
        + official.StolenBases + official.CaughtStealing
        + official.SacrificeFlies + official.SacrificeHits + official.HitIntoDoublePlays > 0;

    private static bool DidSomething(BoxscorePitchingLine official, int outs) =>
        outs + official.BattersFaced + official.Hits + official.Runs + official.EarnedRuns
        + official.Walks + official.HitByPitch + official.Strikeouts + official.HomeRuns > 0;
}

/// <summary>One game's published lines — what <see cref="PublishedLines.Choose"/> decided.</summary>
public sealed class PublishedGame
{
    public required IReadOnlyList<PublishedBattingStats> Batting { get; init; }
    public required IReadOnlyList<PublishedPitchingStats> Pitching { get; init; }
}

/// <summary>
/// One player's published batting for one game, and which record it came from. The figures
/// are <see cref="DerivedBattingStats"/>'s, because that is the shape a page reads; what is
/// added is <see cref="Source"/>, and what is dropped is the derivation's own vocabulary —
/// a line of league figures is not a derivation and is never described as one.
/// </summary>
public sealed record PublishedBattingStats
{
    public required string TeamProviderId { get; init; }
    public required string PlayerProviderId { get; init; }
    public required LineSource Source { get; init; }

    public int PlateAppearances { get; init; }
    public int AtBats { get; init; }
    public int Runs { get; init; }
    public int Hits { get; init; }
    public int Doubles { get; init; }
    public int Triples { get; init; }
    public int HomeRuns { get; init; }
    public int RunsBattedIn { get; init; }
    public int Walks { get; init; }
    public int HitByPitch { get; init; }
    public int Strikeouts { get; init; }
    public int StolenBases { get; init; }
    public int CaughtStealing { get; init; }
    public int SacrificeFlies { get; init; }
    public int SacrificeHits { get; init; }
    public int HitIntoDoublePlays { get; init; }
}

/// <summary>One player's published pitching for one game, and which record it came from.</summary>
public sealed record PublishedPitchingStats
{
    public required string TeamProviderId { get; init; }
    public required string PlayerProviderId { get; init; }
    public required LineSource Source { get; init; }

    /// <summary>Outs recorded — thirds of an inning (see <see cref="Innings"/>).</summary>
    public int Outs { get; init; }

    public int BattersFaced { get; init; }
    public int Hits { get; init; }
    public int Runs { get; init; }
    public int EarnedRuns { get; init; }
    public int Walks { get; init; }
    public int HitByPitch { get; init; }
    public int Strikeouts { get; init; }
    public int HomeRuns { get; init; }
}
