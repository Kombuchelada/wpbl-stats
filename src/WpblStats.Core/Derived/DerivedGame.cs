namespace WpblStats.Core.Derived;

/// <summary>
/// One game's complete stat lines derived from play-by-play — the ground truth the
/// sparse official boxscore can't provide (docs/api-recon.md caveat 8). Produced by
/// <see cref="GameDerivation"/>; players and teams are identified by provider ids.
/// Anything the derivation could not interpret lands in <see cref="Problems"/> rather
/// than throwing: an unparseable game is a quarantine case, not a crash.
/// </summary>
public sealed class DerivedGame
{
    public required IReadOnlyList<DerivedBattingStats> Batting { get; init; }
    public required IReadOnlyList<DerivedPitchingStats> Pitching { get; init; }
    public required IReadOnlyList<DerivedTeamTotals> Teams { get; init; }
    public required IReadOnlyList<string> Problems { get; init; }
}

public sealed class DerivedBattingStats
{
    public required string TeamProviderId { get; init; }

    /// <summary>Empty when the play-by-play name matched no roster entry (reported as a problem).</summary>
    public string PlayerProviderId { get; set; } = "";

    public required string PlayerName { get; init; }

    public int PlateAppearances { get; set; }
    public int AtBats { get; set; }
    public int Runs { get; set; }
    public int Hits { get; set; }
    public int Doubles { get; set; }
    public int Triples { get; set; }
    public int HomeRuns { get; set; }
    public int RunsBattedIn { get; set; }
    public int Walks { get; set; }
    public int HitByPitch { get; set; }
    public int Strikeouts { get; set; }
    public int StolenBases { get; set; }
    public int CaughtStealing { get; set; }
    public int SacrificeFlies { get; set; }
    public int SacrificeHits { get; set; }
    public int HitIntoDoublePlays { get; set; }
}

public sealed class DerivedPitchingStats
{
    public required string TeamProviderId { get; init; }

    /// <summary>Empty when the play-by-play name matched no roster entry (reported as a problem).</summary>
    public string PlayerProviderId { get; set; } = "";

    public required string PlayerName { get; init; }

    /// <summary>Outs recorded while pitching — thirds of an inning.</summary>
    public int Outs { get; set; }

    public int BattersFaced { get; set; }
    public int Hits { get; set; }
    public int Runs { get; set; }
    public int EarnedRuns { get; set; }
    public int Walks { get; set; }
    public int HitByPitch { get; set; }
    public int Strikeouts { get; set; }
    public int HomeRuns { get; set; }
}

public sealed class DerivedTeamTotals
{
    public required string TeamProviderId { get; init; }
    public int Runs { get; set; }
    public int Hits { get; set; }
}
