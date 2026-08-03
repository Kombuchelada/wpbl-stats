namespace WpblStats.Core.Domain;

/// <summary>
/// One entry of a game's play-by-play stream, as the provider reports it: a
/// plate-appearance outcome, substitution, or baserunning annotation (the stream mixes
/// all three). Season-scoped through its game. Batter and pitcher are names, not player
/// FKs — the provider gives plays no player ids.
/// </summary>
public class Play
{
    public int Id { get; set; }

    public int GameId { get; set; }
    public Game? Game { get; set; }

    /// <summary>The batting team.</summary>
    public int TeamId { get; set; }
    public Team? Team { get; set; }

    /// <summary>The provider's 1-based play order across the whole game — the upsert key within a game.</summary>
    public int Sequence { get; set; }

    public int Inning { get; set; }
    public InningHalf Half { get; set; }

    public string BatterName { get; set; } = "";
    public string PitcherName { get; set; } = "";

    /// <summary>Outs when the play begins.</summary>
    public int Outs { get; set; }

    /// <summary>Runner names at the start of the play; empty for an unoccupied base.</summary>
    public string RunnerOnFirst { get; set; } = "";
    public string RunnerOnSecond { get; set; } = "";
    public string RunnerOnThird { get; set; } = "";

    public string Narrative { get; set; } = "";

    /// <summary>Provider event type, e.g. "strikeout", "double" — "unknown" for substitutions and annotations.</summary>
    public string EventType { get; set; } = "";

    public bool IsHit { get; set; }
    public bool IsScoringPlay { get; set; }
    public int RunsScored { get; set; }

    /// <summary>Pitch codes in pitch order, e.g. "KFBS" (see <see cref="PitchCodes"/>); empty for non-pitch entries.</summary>
    public string PitchSequence { get; set; } = "";

    public int Balls { get; set; }
    public int Strikes { get; set; }
    public int Fouls { get; set; }

    public List<Pitch> Pitches { get; set; } = [];
}
