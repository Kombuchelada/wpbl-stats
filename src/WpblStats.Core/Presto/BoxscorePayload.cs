using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using WpblStats.Core.Domain;

namespace WpblStats.Core.Presto;

/// <summary>
/// A parsed snapshot of <c>GET /v1/games/{id}/boxscore</c> — linescore, totals, and
/// per-player batting/pitching lines for both teams. Presto omits zero-valued stat keys,
/// so every stat reads as 0 when absent; full derived completeness comes later from
/// play-by-play (the raw payload keeps the plays we don't parse here).
/// </summary>
public sealed class BoxscorePayload
{
    public required string GameId { get; init; }
    public required string GameStatus { get; init; }
    public required DateTimeOffset? SourceUpdatedAt { get; init; }

    /// <summary>Null iff <see cref="IsEmptyShell"/> — the shell carries no team data worth keeping.</summary>
    public required BoxscoreTeam? AwayTeam { get; init; }
    public required BoxscoreTeam? HomeTeam { get; init; }

    /// <summary>
    /// Play-by-play in game order; empty for shells and games without play data. Mixes
    /// plate-appearance outcomes with substitutions and baserunning annotations
    /// (docs/api-recon.md caveat 1) — this is the raw stream, unfiltered.
    /// </summary>
    public required IReadOnlyList<BoxscorePlay> Plays { get; init; }

    /// <summary>
    /// TrackMan measurements, absent from most payloads: tracking arrives by
    /// reconciliation days after a game is final, and only for games where TrackMan
    /// ran. The provider serves at most the newest 200 — this is a window, not the
    /// game's full tracking record (docs/api-recon.md, "TrackMan").
    /// </summary>
    public required IReadOnlyList<BoxscoreTrackingActivity> TrackingActivities { get; init; }

    /// <summary>
    /// The provider serves pre-game "empty shell" boxscores for unplayed (and ghost)
    /// games: blank team ids and codes, null line/players/starters. A shell carries
    /// nothing to ingest — it is not an error, and not proof the game hasn't started
    /// (see docs/api-recon.md, "Ghost schedule entries").
    /// </summary>
    [MemberNotNullWhen(false, nameof(AwayTeam), nameof(HomeTeam))]
    public bool IsEmptyShell => AwayTeam is null;

    public static BoxscorePayload Parse(string json)
    {
        var envelope = JsonSerializer.Deserialize<WireEnvelope>(json)
            ?? throw new FormatException("Boxscore payload deserialized to null.");
        var wire = envelope.Boxscore
            ?? throw new FormatException("Boxscore payload has no 'boxscore' object.");
        if (string.IsNullOrEmpty(wire.GameId))
            throw new FormatException("Boxscore payload is missing 'game_id'.");

        var isShell = wire.Teams is null || wire.Teams.All(t =>
            string.IsNullOrEmpty(t.Id) && t.Players is null or [] && t.Line is null or []);

        return new BoxscorePayload
        {
            GameId = wire.GameId,
            GameStatus = wire.GameStatus ?? "",
            SourceUpdatedAt = wire.SourceUpdatedAt,
            AwayTeam = isShell ? null : ToTeam(wire, "away"),
            HomeTeam = isShell ? null : ToTeam(wire, "home"),
            Plays = isShell ? [] : (wire.Plays ?? []).Select(p => ToPlay(p, wire.GameId)).ToList(),
            TrackingActivities = (wire.TrackingActivity ?? [])
                .Select(t => ToTrackingActivity(t, wire.GameId)).ToList(),
        };
    }

    /// <summary>
    /// Maps one wire activity. Shared with <see cref="TrackingActivityPayload"/> rather
    /// than duplicated: the dedicated activity endpoint serves the same 34 keys as this
    /// embed, so a second copy of 30 assignments would be a second thing to get wrong.
    /// </summary>
    internal static BoxscoreTrackingActivity ToTrackingActivity(WireTrackingActivity wire, string gameId)
    {
        if (string.IsNullOrEmpty(wire.ActivityId))
            throw new FormatException($"Tracking activity is missing 'activity_id' (game_id: '{gameId}').");

        return new BoxscoreTrackingActivity
        {
            ActivityId = wire.ActivityId,
            TrackingSource = wire.Provider ?? "",
            SessionId = wire.SessionId ?? "",
            PlayId = wire.PlayId ?? "",
            EventType = wire.EventType ?? "",
            Kind = wire.Kind ?? "",
            Sequence = wire.Sequence,
            OccurredAt = wire.OccurredAt ?? throw new FormatException(
                $"Tracking activity '{wire.ActivityId}' is missing 'occurred_at' (game_id: '{gameId}')."),
            Inning = wire.Inning,
            // Unlike a play's half, a tracking half is often absent — the provider serves
            // a quarter of the activities with no game placement at all.
            Half = wire.Half switch
            {
                null => null,
                "top" => InningHalf.Top,
                "bottom" => InningHalf.Bottom,
                _ => throw new FormatException(
                    $"Tracking activity '{wire.ActivityId}' has unrecognized half '{wire.Half}' (game_id: '{gameId}')."),
            },
            PitcherProviderId = wire.PitcherId ?? "",
            BatterProviderId = wire.BatterId ?? "",
            TrackingPitcherId = wire.ProviderPitcherId ?? "",
            TrackingBatterId = wire.ProviderBatterId ?? "",
            PitcherName = wire.PitcherName ?? "",
            BatterName = wire.BatterName ?? "",
            PitchType = wire.PitchType ?? "",
            HitType = wire.HitType ?? "",
            ReleaseSpeed = wire.ReleaseSpeed,
            SpinRateRpm = wire.SpinRateRpm,
            Extension = wire.Extension,
            VerticalBreak = wire.VerticalBreak,
            HorizontalBreak = wire.HorizontalBreak,
            PlateLocationHeight = wire.PlateLocationHeight,
            PlateLocationSide = wire.PlateLocationSide,
            ExitSpeed = wire.ExitSpeed,
            LaunchAngleDeg = wire.LaunchAngleDeg,
            HorizontalAngleDeg = wire.HorizontalAngleDeg,
            Distance = wire.Distance,
            SpeedUnit = wire.SpeedUnit ?? "",
            DistanceUnit = wire.DistanceUnit ?? "",
        };
    }

    private static BoxscorePlay ToPlay(WirePlay wire, string gameId)
    {
        if (string.IsNullOrEmpty(wire.TeamId))
            throw new FormatException($"Play {wire.Sequence} is missing 'team_id' (game_id: '{gameId}').");

        return new BoxscorePlay
        {
            Sequence = wire.Sequence,
            Inning = wire.Inning,
            Half = wire.Half switch
            {
                "top" => InningHalf.Top,
                "bottom" => InningHalf.Bottom,
                _ => throw new FormatException(
                    $"Play {wire.Sequence} has unrecognized half '{wire.Half}' (game_id: '{gameId}')."),
            },
            BattingTeamId = wire.TeamId,
            BatterName = wire.BatterName ?? "",
            PitcherName = wire.PitcherName ?? "",
            Outs = wire.Outs,
            // The wire's bases_occupied/bases_loaded aggregates are dropped: verified
            // across every archived play to derive exactly from the three runner fields.
            RunnerOnFirst = wire.FirstBase ?? "",
            RunnerOnSecond = wire.SecondBase ?? "",
            RunnerOnThird = wire.ThirdBase ?? "",
            Narrative = wire.Narrative ?? "",
            EventType = wire.EventType ?? "",
            IsHit = wire.IsHit,
            IsScoringPlay = wire.IsScoringPlay,
            RunsScored = wire.RunsScored,
            // The wire's pitch_events[] is the same string re-encoded, with unreliable
            // labels (docs/api-recon.md caveat 13) — the code characters are the record.
            PitchSequence = wire.PitchSequence ?? "",
            Balls = wire.Balls,
            Strikes = wire.Strikes,
            Fouls = wire.Fouls,
        };
    }

    private static BoxscoreTeam ToTeam(WireBoxscore wire, string side)
    {
        var team = wire.Teams?.SingleOrDefault(t => t.Side == side)
            ?? throw new FormatException($"Boxscore payload has no '{side}' team (game_id: '{wire.GameId}').");
        if (string.IsNullOrEmpty(team.Id))
            throw new FormatException($"Boxscore '{side}' team is missing 'id' (game_id: '{wire.GameId}').");

        return new BoxscoreTeam
        {
            TeamId = team.Id,
            Name = team.Name ?? "",
            InningRuns = (team.Line ?? []).OrderBy(i => i.Inning).Select(i => i.Runs).ToList(),
            Runs = team.Totals?.Runs ?? 0,
            Hits = team.Totals?.Hits ?? 0,
            Errors = team.Totals?.Errors ?? 0,
            // Bench players who never appeared come through with an empty id and no stat
            // sections; without a provider id there is nothing to upsert, so drop them.
            Players = (team.Players ?? [])
                .Where(p => !string.IsNullOrEmpty(p.Id))
                .Select(ToPlayer)
                .ToList(),
            // An id-less entry that *does* carry a stat line is not a bench player but a
            // provider defect (caveat 9): it appeared with a line we cannot key to
            // anyone. Dropping it silently would hide a real line, and throwing would
            // block every later snapshot of the game — so it is carried through as a
            // reconciliation problem, and the game quarantines until the id arrives.
            UnidentifiedPlayers = (team.Players ?? [])
                .Where(p => string.IsNullOrEmpty(p.Id)
                    && (p.Hitting is not null || p.Pitching is not null || p.Fielding is not null))
                .Select(p => p.Name ?? "")
                .ToList(),
        };
    }

    private static BoxscorePlayer ToPlayer(WirePlayer wire, int entryOrder)
    {
        if (string.IsNullOrEmpty(wire.Id))
            throw new FormatException($"Boxscore player '{wire.Name}' is missing 'id'.");

        return new BoxscorePlayer
        {
            PlayerId = wire.Id,
            Name = wire.Name ?? "",
            Position = wire.Position ?? "",
            LineupSpot = Int(wire.Spot),
            EntryOrder = entryOrder,
            Uniform = wire.Uniform ?? "",
            Bats = wire.Bats ?? "",
            Throws = wire.Throws ?? "",
            Batting = wire.Hitting is null ? null : new BoxscoreBattingLine
            {
                AtBats = Int(wire.Hitting, "ab"),
                Runs = Int(wire.Hitting, "r"),
                Hits = Int(wire.Hitting, "h"),
                RunsBattedIn = Int(wire.Hitting, "rbi"),
                Walks = Int(wire.Hitting, "bb"),
                Strikeouts = Int(wire.Hitting, "so"),
                Doubles = Int(wire.Hitting, "double"),
                Triples = Int(wire.Hitting, "triple"),
                HomeRuns = Int(wire.Hitting, "hr"),
                HitByPitch = Int(wire.Hitting, "hbp"),
                StolenBases = Int(wire.Hitting, "sb"),
                CaughtStealing = Int(wire.Hitting, "cs"),
                SacrificeFlies = Int(wire.Hitting, "sf"),
                SacrificeHits = Int(wire.Hitting, "sh"),
                HitIntoDoublePlays = Int(wire.Hitting, "hitdp"),
            },
            Pitching = wire.Pitching is null ? null : new BoxscorePitchingLine
            {
                AppearanceOrder = Int(wire.Pitching, "appear"),
                InningsPitched = Str(wire.Pitching, "ip"),
                Hits = Int(wire.Pitching, "h"),
                Runs = Int(wire.Pitching, "r"),
                EarnedRuns = Int(wire.Pitching, "er"),
                Walks = Int(wire.Pitching, "bb"),
                Strikeouts = Int(wire.Pitching, "so"),
                BattersFaced = Int(wire.Pitching, "bf"),
                HitByPitch = Int(wire.Pitching, "hbp"),
                HomeRuns = Int(wire.Pitching, "hr"),
            },
            // Present on most players and absent on the rest, which is the substantive
            // difference from the two groups above: a null here means she never took the
            // field, where a zeroed po/a/e means she took it and had no chance.
            Fielding = wire.Fielding is null ? null : new BoxscoreFieldingLine
            {
                Putouts = Int(wire.Fielding, "po"),
                Assists = Int(wire.Fielding, "a"),
                Errors = Int(wire.Fielding, "e"),
                DoublePlays = Int(wire.Fielding, "indp"),
                StolenBasesAllowed = Int(wire.Fielding, "sba"),
                CaughtStealingBy = Int(wire.Fielding, "csb"),
                PassedBalls = Int(wire.Fielding, "pb"),
                CatcherInterference = Int(wire.Fielding, "ci"),
            },
        };
    }

    // Stat values arrive as strings ("5", "7.0", ".600"); omitted keys mean zero.
    private static int Int(Dictionary<string, string?> stats, string key) =>
        stats.TryGetValue(key, out var value) ? Int(value) : 0;

    private static int Int(string? value) =>
        int.TryParse(value, out var parsed) ? parsed : 0;

    private static string Str(Dictionary<string, string?> stats, string key) =>
        stats.TryGetValue(key, out var value) ? value ?? "" : "";

    private sealed class WireEnvelope
    {
        [JsonPropertyName("boxscore")] public WireBoxscore? Boxscore { get; set; }
    }

    private sealed class WireBoxscore
    {
        [JsonPropertyName("game_id")] public string? GameId { get; set; }
        [JsonPropertyName("game_status")] public string? GameStatus { get; set; }
        [JsonPropertyName("source_updated_at")] public DateTimeOffset? SourceUpdatedAt { get; set; }
        [JsonPropertyName("teams")] public List<WireTeam>? Teams { get; set; }
        [JsonPropertyName("plays")] public List<WirePlay>? Plays { get; set; }
        [JsonPropertyName("tracking_activity")] public List<WireTrackingActivity>? TrackingActivity { get; set; }
    }

    // Measurements arrive as real JSON numbers, unlike the stat groups' strings — but
    // caveat 6 ("everything numeric is a string") has earned permanent defensiveness.
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    internal sealed class WireTrackingActivity
    {
        [JsonPropertyName("activity_id")] public string? ActivityId { get; set; }

        /// <summary>
        /// Read only by <see cref="TrackingActivityPayload"/>, which has no other way to
        /// check that a page was filed under the right game; the embed's items are already
        /// inside the game they belong to.
        /// </summary>
        [JsonPropertyName("game_id")] public string? GameId { get; set; }
        [JsonPropertyName("provider")] public string? Provider { get; set; }
        [JsonPropertyName("session_id")] public string? SessionId { get; set; }
        [JsonPropertyName("play_id")] public string? PlayId { get; set; }
        [JsonPropertyName("event_type")] public string? EventType { get; set; }
        [JsonPropertyName("kind")] public string? Kind { get; set; }
        [JsonPropertyName("sequence")] public int Sequence { get; set; }
        [JsonPropertyName("occurred_at")] public DateTimeOffset? OccurredAt { get; set; }
        [JsonPropertyName("inning")] public int? Inning { get; set; }
        [JsonPropertyName("half")] public string? Half { get; set; }
        [JsonPropertyName("pitcher_id")] public string? PitcherId { get; set; }
        [JsonPropertyName("batter_id")] public string? BatterId { get; set; }
        [JsonPropertyName("provider_pitcher_id")] public string? ProviderPitcherId { get; set; }
        [JsonPropertyName("provider_batter_id")] public string? ProviderBatterId { get; set; }
        [JsonPropertyName("pitcher_name")] public string? PitcherName { get; set; }
        [JsonPropertyName("batter_name")] public string? BatterName { get; set; }
        [JsonPropertyName("pitch_type")] public string? PitchType { get; set; }
        [JsonPropertyName("hit_type")] public string? HitType { get; set; }
        [JsonPropertyName("release_speed")] public double? ReleaseSpeed { get; set; }
        [JsonPropertyName("spin_rate_rpm")] public double? SpinRateRpm { get; set; }
        [JsonPropertyName("extension")] public double? Extension { get; set; }
        [JsonPropertyName("vertical_break")] public double? VerticalBreak { get; set; }
        [JsonPropertyName("horizontal_break")] public double? HorizontalBreak { get; set; }
        [JsonPropertyName("plate_location_height")] public double? PlateLocationHeight { get; set; }
        [JsonPropertyName("plate_location_side")] public double? PlateLocationSide { get; set; }
        [JsonPropertyName("exit_speed")] public double? ExitSpeed { get; set; }
        [JsonPropertyName("launch_angle_deg")] public double? LaunchAngleDeg { get; set; }
        [JsonPropertyName("horizontal_angle_deg")] public double? HorizontalAngleDeg { get; set; }
        [JsonPropertyName("distance")] public double? Distance { get; set; }
        [JsonPropertyName("speed_unit")] public string? SpeedUnit { get; set; }
        [JsonPropertyName("distance_unit")] public string? DistanceUnit { get; set; }
    }

    private sealed class WirePlay
    {
        [JsonPropertyName("sequence")] public int Sequence { get; set; }
        [JsonPropertyName("inning")] public int Inning { get; set; }
        [JsonPropertyName("half")] public string? Half { get; set; }
        [JsonPropertyName("team_id")] public string? TeamId { get; set; }
        [JsonPropertyName("batter_name")] public string? BatterName { get; set; }
        [JsonPropertyName("pitcher_name")] public string? PitcherName { get; set; }
        [JsonPropertyName("outs")] public int Outs { get; set; }
        [JsonPropertyName("first_base")] public string? FirstBase { get; set; }
        [JsonPropertyName("second_base")] public string? SecondBase { get; set; }
        [JsonPropertyName("third_base")] public string? ThirdBase { get; set; }
        [JsonPropertyName("narrative")] public string? Narrative { get; set; }
        [JsonPropertyName("event_type")] public string? EventType { get; set; }
        [JsonPropertyName("is_hit")] public bool IsHit { get; set; }
        [JsonPropertyName("is_scoring_play")] public bool IsScoringPlay { get; set; }
        [JsonPropertyName("runs_scored")] public int RunsScored { get; set; }
        [JsonPropertyName("pitch_sequence")] public string? PitchSequence { get; set; }
        [JsonPropertyName("balls")] public int Balls { get; set; }
        [JsonPropertyName("strikes")] public int Strikes { get; set; }
        [JsonPropertyName("fouls")] public int Fouls { get; set; }
    }

    private sealed class WireTeam
    {
        [JsonPropertyName("side")] public string? Side { get; set; }
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("line")] public List<WireInning>? Line { get; set; }
        [JsonPropertyName("totals")] public WireTotals? Totals { get; set; }
        [JsonPropertyName("players")] public List<WirePlayer>? Players { get; set; }
    }

    private sealed class WireInning
    {
        [JsonPropertyName("inning")] public int Inning { get; set; }
        [JsonPropertyName("runs")] public int Runs { get; set; }
    }

    private sealed class WireTotals
    {
        [JsonPropertyName("runs")] public int Runs { get; set; }
        [JsonPropertyName("hits")] public int Hits { get; set; }
        [JsonPropertyName("errors")] public int Errors { get; set; }
    }

    private sealed class WirePlayer
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("position")] public string? Position { get; set; }
        [JsonPropertyName("spot")] public string? Spot { get; set; }
        [JsonPropertyName("uniform")] public string? Uniform { get; set; }
        [JsonPropertyName("bats")] public string? Bats { get; set; }
        [JsonPropertyName("throws")] public string? Throws { get; set; }
        [JsonPropertyName("hitting")] public Dictionary<string, string?>? Hitting { get; set; }
        [JsonPropertyName("pitching")] public Dictionary<string, string?>? Pitching { get; set; }
        [JsonPropertyName("fielding")] public Dictionary<string, string?>? Fielding { get; set; }
    }
}

/// <summary>One team's half of a boxscore: linescore, totals, and player lines.</summary>
public sealed class BoxscoreTeam
{
    public required string TeamId { get; init; }
    public required string Name { get; init; }

    /// <summary>Runs per inning in inning order; shorter than the game while it's in progress.</summary>
    public required IReadOnlyList<int> InningRuns { get; init; }

    public required int Runs { get; init; }
    public required int Hits { get; init; }
    public required int Errors { get; init; }
    public required IReadOnlyList<BoxscorePlayer> Players { get; init; }

    /// <summary>
    /// Names of players the provider gave a stat line but no id (docs/api-recon.md
    /// caveat 9). There is nothing to key their line to, so they are not on
    /// <see cref="Players"/>; reconciliation reports them, which quarantines the game.
    /// Normally empty.
    /// </summary>
    public IReadOnlyList<string> UnidentifiedPlayers { get; init; } = [];
}

/// <summary>One player's boxscore entry. Bench players carry neither a batting nor a pitching line.</summary>
public sealed class BoxscorePlayer
{
    public required string PlayerId { get; init; }
    public required string Name { get; init; }
    public required string Position { get; init; }
    public required int LineupSpot { get; init; }

    /// <summary>Index within the team's player list — orders substitutes after starters at the same spot.</summary>
    public required int EntryOrder { get; init; }

    /// <summary>Bio fields as provided; empty when the provider omits them.</summary>
    public required string Uniform { get; init; }
    public required string Bats { get; init; }
    public required string Throws { get; init; }

    public required BoxscoreBattingLine? Batting { get; init; }
    public required BoxscorePitchingLine? Pitching { get; init; }

    /// <summary>
    /// Null where the provider sent no <c>fielding</c> block. Every carded player in the
    /// archive to date has one — a designated hitter included, as all-zero — and the
    /// entries without are the id-less bench names this type never reaches (api-recon
    /// caveat 37). Modelled as nullable because the provider may yet omit one, and an
    /// absent block is not the same claim as a zeroed one.
    /// </summary>
    public required BoxscoreFieldingLine? Fielding { get; init; }
}

/// <summary>
/// One entry of the play-by-play stream: a plate-appearance outcome, substitution, or
/// baserunning annotation. Batter and pitcher arrive as names only — the provider gives
/// plays no player ids.
/// </summary>
public sealed class BoxscorePlay
{
    /// <summary>The provider's 1-based play order across the whole game.</summary>
    public required int Sequence { get; init; }

    public required int Inning { get; init; }
    public required InningHalf Half { get; init; }

    /// <summary>Provider id of the batting team.</summary>
    public required string BattingTeamId { get; init; }

    public required string BatterName { get; init; }
    public required string PitcherName { get; init; }

    /// <summary>Outs when the play begins.</summary>
    public required int Outs { get; init; }

    /// <summary>Runner names at the start of the play; empty for an unoccupied base.</summary>
    public required string RunnerOnFirst { get; init; }
    public required string RunnerOnSecond { get; init; }
    public required string RunnerOnThird { get; init; }

    public required string Narrative { get; init; }

    /// <summary>Provider event type, e.g. "strikeout", "double" — "unknown" for substitutions and annotations.</summary>
    public required string EventType { get; init; }

    public required bool IsHit { get; init; }
    public required bool IsScoringPlay { get; init; }
    public required int RunsScored { get; init; }

    /// <summary>Pitch codes in pitch order, e.g. "KFBS" (see <see cref="PitchCodes"/>); empty for non-pitch entries.</summary>
    public required string PitchSequence { get; init; }

    public required int Balls { get; init; }
    public required int Strikes { get; init; }
    public required int Fouls { get; init; }
}

/// <summary>
/// One TrackMan measurement from the payload's <c>tracking_activity</c> list — a pitch,
/// or a batted ball carrying the pitch that produced it. Field semantics as on
/// <see cref="Domain.TrackingActivity"/>; empty strings and nulls are the provider's
/// omissions, kept as such.
/// </summary>
public sealed class BoxscoreTrackingActivity
{
    public required string ActivityId { get; init; }
    public required string TrackingSource { get; init; }
    public required string SessionId { get; init; }
    public required string PlayId { get; init; }
    public required string EventType { get; init; }
    public required string Kind { get; init; }
    public required int Sequence { get; init; }
    public required DateTimeOffset OccurredAt { get; init; }
    public required int? Inning { get; init; }
    public required InningHalf? Half { get; init; }
    public required string PitcherProviderId { get; init; }
    public required string BatterProviderId { get; init; }
    public required string TrackingPitcherId { get; init; }
    public required string TrackingBatterId { get; init; }
    public required string PitcherName { get; init; }
    public required string BatterName { get; init; }
    public required string PitchType { get; init; }
    public required string HitType { get; init; }
    public required double? ReleaseSpeed { get; init; }
    public required double? SpinRateRpm { get; init; }
    public required double? Extension { get; init; }
    public required double? VerticalBreak { get; init; }
    public required double? HorizontalBreak { get; init; }
    public required double? PlateLocationHeight { get; init; }
    public required double? PlateLocationSide { get; init; }
    public required double? ExitSpeed { get; init; }
    public required double? LaunchAngleDeg { get; init; }
    public required double? HorizontalAngleDeg { get; init; }
    public required double? Distance { get; init; }
    public required string SpeedUnit { get; init; }
    public required string DistanceUnit { get; init; }
}

public sealed class BoxscoreBattingLine
{
    public required int AtBats { get; init; }
    public required int Runs { get; init; }
    public required int Hits { get; init; }
    public required int RunsBattedIn { get; init; }
    public required int Walks { get; init; }
    public required int Strikeouts { get; init; }
    public required int Doubles { get; init; }
    public required int Triples { get; init; }
    public required int HomeRuns { get; init; }
    public required int HitByPitch { get; init; }
    public required int StolenBases { get; init; }
    public required int CaughtStealing { get; init; }
    public required int SacrificeFlies { get; init; }
    public required int SacrificeHits { get; init; }
    public required int HitIntoDoublePlays { get; init; }
}

/// <summary>
/// One player's fielding from the boxscore's <c>fielding</c> sub-object. The provider
/// sends <c>po</c>/<c>a</c>/<c>e</c> always and the rest only when non-zero, so an absent
/// key is a zero here like everywhere else in this payload.
/// </summary>
public sealed class BoxscoreFieldingLine
{
    public required int Putouts { get; init; }
    public required int Assists { get; init; }
    public required int Errors { get; init; }

    /// <summary>The provider's <c>indp</c> — double plays she took part in.</summary>
    public required int DoublePlays { get; init; }

    /// <summary>The provider's <c>sba</c> — bases stolen with her in the battery.</summary>
    public required int StolenBasesAllowed { get; init; }

    /// <summary>The provider's <c>csb</c> — runners caught stealing with her in the battery.</summary>
    public required int CaughtStealingBy { get; init; }

    public required int PassedBalls { get; init; }

    /// <summary>The provider's <c>ci</c>, which no archived player line has ever carried.</summary>
    public required int CatcherInterference { get; init; }
}

public sealed class BoxscorePitchingLine
{
    /// <summary>The provider's 1-based pitching-change order within the game.</summary>
    public required int AppearanceOrder { get; init; }

    /// <summary>Verbatim provider innings-pitched string, e.g. "2.2" (baseball thirds notation).</summary>
    public required string InningsPitched { get; init; }

    public required int Hits { get; init; }
    public required int Runs { get; init; }
    public required int EarnedRuns { get; init; }
    public required int Walks { get; init; }
    public required int Strikeouts { get; init; }
    public required int BattersFaced { get; init; }
    public required int HitByPitch { get; init; }
    public required int HomeRuns { get; init; }
}
