using WpblStats.Core.Derived;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The seam-2 reconciliation suite: raw boxscore payload → derived stat lines, no HTTP,
/// no database. For every archived final game, play-by-play-derived totals must equal the
/// official boxscore's — this is the release gate for parser changes.
/// </summary>
public sealed class ReconciliationTests
{
    public static TheoryData<string> FinalSnapshots => ArchiveBoxscores.FinalSnapshotPaths();

    [Theory]
    [MemberData(nameof(FinalSnapshots))]
    public void EveryArchivedFinalGame_ReconcilesCleanly(string path)
    {
        var report = Reconciliation.Reconcile(ArchiveBoxscores.Load(path));

        Assert.True(report.IsClean,
            $"{Path.GetFileName(path)} does not reconcile:\n{string.Join("\n", report.Discrepancies)}");
    }

    [Fact]
    public void Derivation_FillsCategoriesTheSparseBoxscoreOmits()
    {
        // 2026-08-02 LA @ NY (Final - Weather Delay): the archived game with the richest
        // play-by-play — a home run, steals, a sacrifice fly, and a double play.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-8alsgvzc90ypwphl-20260803T164856Z.json")));

        var benites = Batting(derived, "Denae Benites");
        Assert.Equal(1, benites.HomeRuns);
        Assert.Equal(1, benites.StolenBases);
        Assert.Equal(4, benites.Hits);

        Assert.Equal(1, Batting(derived, "Madison Willan").SacrificeFlies);
        Assert.Equal(1, Batting(derived, "London Studer").HitIntoDoublePlays);
        Assert.Equal(1, Batting(derived, "Amira Hondras").Doubles);

        // Sato pitched innings 1–3 (9 outs); the narrative marks three of the seven runs
        // she allowed unearned.
        var sato = Pitching(derived, "Ayami Sato");
        Assert.Equal(9, sato.Outs);
        Assert.Equal(7, sato.Runs);
        Assert.Equal(4, sato.EarnedRuns);

        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void PickoffRuledCaughtStealing_ChargesTheRunnerWhoWasPickedOff()
    {
        // 2026-08-06 (tcvtrxvuqrl488nu) introduced a clause the grammar had not seen:
        // "Rakyung Kim out at second p to 1b, picked off, caught stealing." The whole
        // clause has to match, or the lazy name group stops at the bare "caught
        // stealing" and charges the CS to "Rakyung Kim out at second p to 1b, picked
        // off," — a name no roster has (api-recon caveat 15).
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-tcvtrxvuqrl488nu-20260807T030911Z.json")));

        Assert.Equal(1, Batting(derived, "Rakyung Kim").CaughtStealing);
        Assert.DoesNotContain(derived.Batting, b => b.PlayerName.Contains("picked off"));
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void StealAndScoreInOneClause_CreditBothToTheRunnerWhoseNameOpensIt()
    {
        // 2026-08-07 (qik38y6p8336rqzc) put a steal and the run it led to in a single
        // clause: "Jua Park stole third, scored on an error by c, unearned." Matching
        // the run first lets the lazy name group stop at that inner " scored" and
        // credit "Jua Park stole third," — a phantom — so the steal is matched first
        // (api-recon caveat 15).
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-qik38y6p8336rqzc-20260808T015753Z.json")));

        var park = Batting(derived, "Jua Park");
        Assert.Equal(1, park.StolenBases);
        Assert.Equal(1, park.Runs);
        Assert.DoesNotContain(derived.Batting, b => b.PlayerName.Contains("stole"));

        // The run is charged to the pitcher who let Park reach, and it is unearned.
        var sato = Pitching(derived, "Ayami Sato");
        Assert.Equal(1, sato.Runs);
        Assert.Equal(0, sato.EarnedRuns);
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void BatterThrownOutStretchingHisHit_KeepsTheHitAndCountsTheOut()
    {
        // Same game: "Maggie Foxx singled down the lf line, out at second lf to ss."
        // The out rides in the batter clause rather than a trailing runner clause, so
        // missing it leaves the half-inning an out short for every play after it.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-qik38y6p8336rqzc-20260808T015753Z.json")));

        Assert.Equal(2, Batting(derived, "Maggie Foxx").Hits);
        Assert.Equal(3, Pitching(derived, "Rosi del Castillo").Outs);
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void PlayerWithAStatLineButNoId_QuarantinesRatherThanFailingTheSnapshot()
    {
        // The corruption here is the provider's own: for twenty-two minutes after the
        // 2026-08-07 game went final it served Peyton Coria's pitching line with
        // `id: ""`. Caveat 9's bench-player rule drops id-less entries, but one
        // carrying a stat line is a defect — parsing must not throw (that would block
        // every later snapshot of the game) and must not drop it silently.
        var payload = ArchiveBoxscores.Load(FixturePath("boxscore-corrupted-coria-missing-id.json"));

        Assert.DoesNotContain(payload.AwayTeam!.Players, p => p.Name == "Peyton Coria");
        Assert.Contains("Peyton Coria", payload.AwayTeam.UnidentifiedPlayers);

        var report = Reconciliation.Reconcile(payload);
        Assert.False(report.IsClean);
        Assert.Contains(report.Discrepancies, d => d.Contains("Peyton Coria") && d.Contains("no id"));
    }

    [Fact]
    public void CorruptedBoxscore_ReportsTheSpecificDiscrepancy()
    {
        // A real payload with one official stat tampered: Gianelloni's hits 3 → 4.
        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-corrupted-gianelloni-hits.json")));

        Assert.False(report.IsClean);
        var discrepancy = Assert.Single(report.Discrepancies);
        Assert.Contains("Amanda Gianelloni", discrepancy);
        Assert.Contains("H", discrepancy);
        Assert.Contains("3", discrepancy);
        Assert.Contains("4", discrepancy);
    }

    private static string FixturePath(string fileName) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", fileName);

    private static DerivedBattingStats Batting(DerivedGame derived, string playerName) =>
        Assert.Single(derived.Batting, b => b.PlayerName == playerName);

    private static DerivedPitchingStats Pitching(DerivedGame derived, string playerName) =>
        Assert.Single(derived.Pitching, p => p.PlayerName == playerName);
}
