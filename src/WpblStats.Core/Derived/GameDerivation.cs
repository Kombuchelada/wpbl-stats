using System.Text.RegularExpressions;
using WpblStats.Core.Domain;
using WpblStats.Core.Presto;

namespace WpblStats.Core.Derived;

/// <summary>
/// Derives complete batting and pitching lines from a final game's play-by-play stream.
/// The provider's boxscore omits zero-valued keys and the plays are the only complete
/// record (docs/api-recon.md caveat 8), so this parser is the source of every aggregate
/// on the site; <see cref="Reconciliation"/> proves it against the official totals.
///
/// The narrative grammar is strict on purpose: any clause this parser does not
/// recognize becomes a problem (and thereby a quarantined game) instead of a silently
/// wrong number. Internal consistency is checked as it goes — each play's derived out
/// count is validated against the next play's <c>outs</c> field, and derived runner
/// scores against <c>runs_scored</c>.
/// </summary>
public static class GameDerivation
{
    /// <summary>
    /// The phrases a player name can never contain, in the order they enter the name
    /// guard's alternation. Public so the property test asserting the invariant reads it
    /// from here rather than keeping a copy that can drift.
    /// </summary>
    public static readonly string[] ActionPhrases =
        ["stole", "advanced to", "out at", "picked off", "caught stealing", "scored"];

    public static DerivedGame Derive(BoxscorePayload payload)
    {
        if (payload.IsEmptyShell)
            throw new InvalidOperationException(
                $"Cannot derive stats from the empty-shell boxscore of game '{payload.GameId}'.");

        return new Deriver(payload).Run();
    }

    private sealed class Deriver(BoxscorePayload payload)
    {
        private readonly List<string> _problems = [];

        // Accumulators keyed by (provider team id, player name as the plays spell it).
        private readonly Dictionary<(string TeamId, string Name), DerivedBattingStats> _batting = [];
        private readonly Dictionary<(string TeamId, string Name), DerivedPitchingStats> _pitching = [];
        private readonly Dictionary<string, DerivedTeamTotals> _teams = [];

        /// <summary>
        /// Which pitcher let each current baserunner reach — runs are charged to that
        /// pitcher, not whoever is pitching when the run scores. Pinch-runners inherit
        /// their predecessor's entry. Cleared between half-innings: nobody is on base
        /// across one, so an entry that survives is a runner the parser lost track of,
        /// and charging a later run to it would be a wrong number rather than a problem
        /// (it charged Elodie Ciamarro's placed-runner run three innings late in
        /// `uqnlzivjhyjg4cj9` — see caveat 28).
        /// </summary>
        private readonly Dictionary<string, string> _pitcherResponsibleFor = [];

        /// <summary>
        /// The runners placed on second to start an extra inning (caveat 28). Their runs
        /// are charged to the pitcher who starts the inning but are never earned, so the
        /// placement has to outlive the play that records it. Half-inning-scoped, like
        /// <see cref="_pitcherResponsibleFor"/>: a woman placed in the 8th who reaches on
        /// her own in the 9th earns that run against the pitcher normally.
        /// </summary>
        private readonly HashSet<string> _placedRunners = [];

        private BoxscorePlay _play = null!;
        private (int Inning, InningHalf Half)? _half;
        private int _expectedOuts;
        private int _outsThisPlay;
        private int _runnerScoresThisPlay;

        public DerivedGame Run()
        {
            _teams[payload.AwayTeam!.TeamId] = new DerivedTeamTotals { TeamProviderId = payload.AwayTeam.TeamId };
            _teams[payload.HomeTeam!.TeamId] = new DerivedTeamTotals { TeamProviderId = payload.HomeTeam.TeamId };

            foreach (var play in payload.Plays.OrderBy(p => p.Sequence))
                ProcessPlay(play);

            ResolvePlayerIds();

            return new DerivedGame
            {
                Batting = _batting.Values.ToList(),
                Pitching = _pitching.Values.ToList(),
                Teams = _teams.Values.ToList(),
                Problems = _problems,
            };
        }

        private void ProcessPlay(BoxscorePlay play)
        {
            _play = play;
            _outsThisPlay = 0;
            _runnerScoresThisPlay = 0;

            if (_half != (play.Inning, play.Half))
            {
                _half = (play.Inning, play.Half);
                _expectedOuts = 0;
                _pitcherResponsibleFor.Clear();
                _placedRunners.Clear();
            }
            if (play.Outs != _expectedOuts)
                Problem($"outs field says {play.Outs} but {_expectedOuts} were derived");

            var segments = SplitSegments(play.Narrative);
            var batterClause = StripPitchCount(segments.FirstOrDefault() ?? "");

            switch (play.EventType)
            {
                case "single":
                    Hit(bases: 1, batterClause);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "double":
                    Hit(bases: 2, batterClause);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "triple":
                    Hit(bases: 3, batterClause);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "home_run":
                    Hit(bases: 4, batterClause);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "walk":
                    PlateAppearance(atBat: false, batterClause);
                    Batter().Walks++;
                    Pitcher().Walks++;
                    Reached(play.BatterName);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "hit_by_pitch":
                    PlateAppearance(atBat: false, batterClause);
                    Batter().HitByPitch++;
                    Pitcher().HitByPitch++;
                    Reached(play.BatterName);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "strikeout":
                    PlateAppearance(atBat: true, batterClause);
                    Batter().Strikeouts++;
                    Pitcher().Strikeouts++;
                    // A dropped third strike can put the batter on ("reached first...");
                    // otherwise the strikeout is the out.
                    if (batterClause.Contains("reached"))
                        Reached(play.BatterName);
                    else
                        Outs(1);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "groundout" or "flyout" or "lineout" or "popup" or "foul_out":
                    PlateAppearance(atBat: true, batterClause);
                    Outs(1);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "sacrifice":
                    PlateAppearance(atBat: false, batterClause);
                    if (batterClause.Contains("sacrifice fly"))
                        Batter().SacrificeFlies++;
                    else
                        Batter().SacrificeHits++;
                    Outs(1);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "fielders_choice":
                    PlateAppearance(atBat: true, batterClause);
                    Reached(play.BatterName);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "out" when DoublePlayPattern.IsMatch(batterClause):
                    PlateAppearance(atBat: true, batterClause);
                    Batter().HitIntoDoublePlays++;
                    Outs(1); // The batter; runners out come from the trailing segments.
                    RunnerSegments(segments.Skip(1));
                    break;
                case "out" or "stolen_base" or "caught_stealing" or "wild_pitch":
                    // Pure baserunning entries: every clause is a runner clause.
                    RunnerSegments(segments);
                    break;
                case "unknown" when PlacedRunnerPattern.IsMatch(batterClause):
                    PlaceRunner(batterClause);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "unknown" when ReachedOnErrorPattern.IsMatch(batterClause):
                    PlateAppearance(atBat: true, batterClause);
                    Reached(play.BatterName);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "unknown":
                    // Substitutions, baserunning annotations, and the occasional
                    // malformed entry (docs/api-recon.md caveat 1) share this type.
                    RunnerSegments(segments);
                    break;
                default:
                    Problem($"unrecognized event_type '{play.EventType}'");
                    break;
            }

            // The provider counts runners batted in, not a home-run batter's own trip
            // (docs/api-recon.md caveat 14) — compare like with like.
            if (_runnerScoresThisPlay != play.RunsScored)
                Problem($"runs_scored says {play.RunsScored} but {_runnerScoresThisPlay} runner scores were derived");

            _expectedOuts += _outsThisPlay;
            if (_expectedOuts > 3)
                Problem($"derived outs reached {_expectedOuts}");
        }

        private void Hit(int bases, string batterClause)
        {
            PlateAppearance(atBat: true, batterClause);
            var batter = Batter();
            batter.Hits++;
            Pitcher().Hits++;
            Team().Hits++;
            switch (bases)
            {
                case 2: batter.Doubles++; break;
                case 3: batter.Triples++; break;
                case 4: batter.HomeRuns++; break;
            }

            if (bases == 4)
            {
                Pitcher().HomeRuns++;
                // The batter's own run; charged to the pitcher who served it.
                ScoreRun(_play.BatterName, _play.PitcherName, unearned: batterClause.Contains("unearned"), fromRunnerClause: false);
            }
            else if (ThrownOutStretchingPattern.IsMatch(batterClause))
            {
                // "Maggie Foxx singled down the lf line, out at second lf to ss" — the
                // hit stands and the batter is out stretching it, in one batter clause
                // rather than the trailing runner clause the out would normally arrive
                // in (caveat 15). Missing the out leaves the half-inning an out short
                // for every play after it.
                Outs(1);
            }
            else
            {
                Reached(_play.BatterName);
            }
        }

        private void PlateAppearance(bool atBat, string batterClause)
        {
            var batter = Batter();
            batter.PlateAppearances++;
            if (atBat)
                batter.AtBats++;
            Pitcher().BattersFaced++;

            var rbi = RbiPattern.Match(batterClause);
            if (rbi.Success)
                batter.RunsBattedIn += rbi.Groups["count"].Success ? int.Parse(rbi.Groups["count"].Value) : 1;
        }

        /// <summary>
        /// The extra-innings tiebreaker: a runner is placed on second to start the half
        /// (caveat 28). She is nobody's plate appearance and reached nothing — the only
        /// stat consequence is that the run she scores is charged to the pitcher who
        /// starts the inning and is never earned.
        /// </summary>
        private void PlaceRunner(string clause)
        {
            // The provider spells the clause with the batter due up in front of the
            // runner — "Elodie Ciamarro London Studer placed on second" — so that name has
            // to come off the front or the runner is a two-woman phantom. Stripping it is
            // conditional on what is left still being a clause: the day the provider drops
            // the prefix, the runner is the whole name and this must not eat it.
            var stripped = clause.StartsWith(_play.BatterName + " ", StringComparison.Ordinal)
                ? clause[(_play.BatterName.Length + 1)..]
                : clause;
            var match = PlacedRunnerPattern.Match(stripped);
            if (!match.Success)
                match = PlacedRunnerPattern.Match(clause);

            var runner = match.Groups["name"].Value;
            _pitcherResponsibleFor[runner] = _play.PitcherName;
            _placedRunners.Add(runner);
        }

        private void RunnerSegments(IEnumerable<string> segments)
        {
            foreach (var segment in segments)
                RunnerSegment(segment);
        }

        private void RunnerSegment(string segment)
        {
            if (segment.Length == 0)
                return; // One archived play carries an empty narrative (caveat 1).

            // Steals are matched before runs: one clause can carry both — "Jua Park
            // stole third, scored on an error by c, unearned" — and the lazy name
            // group of ScoredPattern would otherwise stop at that inner " scored"
            // and credit the run to "Jua Park stole third,", a name no roster has
            // (caveat 15). Testing the steal first keeps the name whole.
            if (Match(segment, StolePattern) is { } stole)
            {
                var name = stole.Groups["name"].Value;
                BattingFor(name).StolenBases++;
                if (stole.Groups["base"].Value == "home" || StoleAndScoredPattern.IsMatch(segment))
                    ScoreRun(name, ResponsiblePitcher(name), unearned: segment.Contains("unearned"), fromRunnerClause: true);
            }
            // Advancements are matched before runs for the same reason steals are:
            // "Jaida Lee advanced to third, scored on an error by lf, unearned" carries
            // both events, and the run belongs to the runner the clause opens with. The
            // advancement itself is no stat, so what is recorded is whatever event the
            // clause carries after it — a run, or an out ("Kate Blunt advanced to
            // second, out at third rf to ss", caveat 15). Rather than a branch per
            // shape, the trailing event is re-read under the runner's own name, so it
            // reaches the same branch it would have arrived in as a clause of its own.
            else if (Match(segment, AdvancedRunnerPattern) is { } advanced)
            {
                if (Match(segment, TrailingEventPattern) is { } trailing)
                    RunnerSegment($"{advanced.Groups["name"].Value} {trailing.Groups["event"].Value}");
            }
            else if (Match(segment, ScoredPattern) is { } scored)
            {
                var name = scored.Groups["name"].Value;
                ScoreRun(name, ResponsiblePitcher(name), unearned: scored.Groups["rest"].Value.Contains("unearned"), fromRunnerClause: true);
            }
            else if (Match(segment, CaughtStealingPattern) is { } caught)
            {
                BattingFor(caught.Groups["name"].Value).CaughtStealing++;
                Outs(1);
            }
            else if (Match(segment, RunnerOutPattern) is not null || Match(segment, PickedOffPattern) is not null)
            {
                Outs(1);
            }
            else if (Match(segment, PinchRanPattern) is { } pinchRan)
            {
                // The new runner inherits the original's pitcher responsibility, and her
                // placement with it: running for a placed runner does not make the run earned.
                var (replaced, runner) = (pinchRan.Groups["for"].Value, pinchRan.Groups["name"].Value);
                if (_pitcherResponsibleFor.TryGetValue(replaced, out var pitcher))
                    _pitcherResponsibleFor[runner] = pitcher;
                if (_placedRunners.Contains(replaced))
                    _placedRunners.Add(runner);
            }
            else if (FailedPickoffPattern.IsMatch(segment)
                || PinchHitPattern.IsMatch(segment)
                || PositionChangePattern.IsMatch(segment)
                || MalformedSubstitutionPattern.IsMatch(segment))
            {
                // Lineup moves carry no stats. The malformed "/  for X." form is the
                // provider's, not ours (caveat 1). Advancements are handled above.
            }
            else
            {
                Problem($"unrecognized narrative clause '{segment}'");
            }
        }

        private void ScoreRun(string scorer, string? responsiblePitcher, bool unearned, bool fromRunnerClause)
        {
            BattingFor(scorer).Runs++;
            Team().Runs++;
            if (fromRunnerClause)
                _runnerScoresThisPlay++;

            if (responsiblePitcher is null or "")
            {
                Problem($"no pitcher is responsible for {scorer}'s run");
                return;
            }

            var pitching = PitchingFor(responsiblePitcher);
            pitching.Runs++;
            // A placed runner's run is charged but never earned, and the narrative does
            // not say so — the tiebreaker rule does (caveat 28).
            if (!unearned && !_placedRunners.Contains(scorer))
                pitching.EarnedRuns++;
        }

        private string? ResponsiblePitcher(string runner) =>
            _pitcherResponsibleFor.GetValueOrDefault(runner);

        private void Reached(string runner)
        {
            _pitcherResponsibleFor[runner] = _play.PitcherName;
            // Reaching on her own retires any placement: she is this pitcher's runner now.
            _placedRunners.Remove(runner);
        }

        private void Outs(int outs)
        {
            _outsThisPlay += outs;
            Pitcher().Outs += outs;
        }

        private DerivedBattingStats Batter() => BattingFor(_play.BatterName);

        private DerivedBattingStats BattingFor(string name)
        {
            var key = (_play.BattingTeamId, name);
            if (!_batting.TryGetValue(key, out var stats))
                _batting[key] = stats = new DerivedBattingStats { TeamProviderId = _play.BattingTeamId, PlayerName = name };
            return stats;
        }

        private DerivedPitchingStats Pitcher() => PitchingFor(_play.PitcherName);

        private DerivedPitchingStats PitchingFor(string name)
        {
            var teamId = FieldingTeamId();
            var key = (teamId, name);
            if (!_pitching.TryGetValue(key, out var stats))
                _pitching[key] = stats = new DerivedPitchingStats { TeamProviderId = teamId, PlayerName = name };
            return stats;
        }

        private DerivedTeamTotals Team() => _teams[_play.BattingTeamId];

        private string FieldingTeamId() =>
            _play.BattingTeamId == payload.AwayTeam!.TeamId ? payload.HomeTeam!.TeamId : payload.AwayTeam.TeamId;

        private void ResolvePlayerIds()
        {
            foreach (var team in new[] { payload.AwayTeam!, payload.HomeTeam! })
            {
                var byName = new Dictionary<string, string>();
                foreach (var player in team.Players)
                {
                    // A duplicate name would make attribution ambiguous — plays carry
                    // names, not ids (docs/api-recon.md, "Boxscore payload").
                    if (!byName.TryAdd(player.Name, player.PlayerId))
                        _problems.Add($"Team {team.TeamId} has two rostered players named '{player.Name}'");
                }

                foreach (var batting in _batting.Values.Where(b => b.TeamProviderId == team.TeamId))
                    Resolve(batting.PlayerName, byName, id => batting.PlayerProviderId = id);
                foreach (var pitching in _pitching.Values.Where(p => p.TeamProviderId == team.TeamId))
                    Resolve(pitching.PlayerName, byName, id => pitching.PlayerProviderId = id);
            }
        }

        private void Resolve(string name, Dictionary<string, string> byName, Action<string> assign)
        {
            if (byName.TryGetValue(name, out var id))
                assign(id);
            else
                _problems.Add($"Play-by-play name '{name}' matches no rostered player");
        }

        private void Problem(string message) =>
            _problems.Add(
                $"Play {_play.Sequence} ({(_play.Half == InningHalf.Top ? "top" : "bottom")} {_play.Inning}): {message}");

        private static Match? Match(string input, Regex pattern)
        {
            var match = pattern.Match(input);
            return match.Success ? match : null;
        }

        /// <summary>Clauses are joined with "; "; the final period is presentation.</summary>
        private static List<string> SplitSegments(string narrative) =>
            narrative.TrimEnd('.').Split("; ").Select(s => s.Trim()).ToList();

        /// <summary>Strips the trailing "(2-1 BSB)" count-and-pitches annotation.</summary>
        private static string StripPitchCount(string clause) =>
            Regex.Replace(clause, @"\s*\(\d+-\d+[^)]*\)$", "");

        /// <summary>
        /// The name group every runner pattern opens with. A player name never contains an
        /// action phrase, so the group cannot span one: without that guard the lazy match
        /// runs past the first event in a two-event clause to reach the second, and the
        /// stat lands on a phantom like "Jaida Lee advanced to third," (api-recon caveat
        /// 15). The guard says where a name ends, not who gets the stat — a clause with two
        /// events still needs a branch that routes each one.
        /// </summary>
        private static readonly string Name =
            @"(?<name>(?:(?!\b(?:" + string.Join("|", ActionPhrases) + @")\b).)+?)";

        private static readonly Regex RbiPattern = new(@", (?:(?<count>\d+) )?RBI\b", RegexOptions.Compiled);
        private static readonly Regex DoublePlayPattern = new(@"\b(?:grounded|lined|flied|popped|hit) into (?:double|triple) play\b", RegexOptions.Compiled);
        private static readonly Regex ReachedOnErrorPattern = new(@"^.+? reached (?:\w+ )?on an? (?:\w+ )?error\b", RegexOptions.Compiled);
        private static readonly Regex ScoredPattern = new(@"^" + Name + @" scored\b(?<rest>.*)$", RegexOptions.Compiled);
        private static readonly Regex StolePattern = new(@"^" + Name + @" stole (?<base>second|third|home)\b", RegexOptions.Compiled);
        /// <summary>A steal the runner scored on, both in one clause (caveat 15).</summary>
        private static readonly Regex StoleAndScoredPattern = new(@"^.+? stole (?:second|third|home)\b.*, scored\b", RegexOptions.Compiled);
        /// <summary>A runner advancing under his own name — the other half of caveat 15's two-event clause.</summary>
        private static readonly Regex AdvancedRunnerPattern = new(@"^" + Name + @" advanced to (?:second|third|home)\b", RegexOptions.Compiled);
        /// <summary>
        /// The second event of a two-event clause, at the comma boundary that starts it:
        /// "…advanced to third, scored on an error by lf, unearned", "…advanced to second,
        /// out at third rf to ss" (caveat 15). The alternation is the set of clause-opening
        /// verbs rather than a catch-all: a trailing phrase that modifies the advancement
        /// instead of following it — "advanced to second on a wild pitch", "…on an error
        /// by ss" — carries no stat and must not be re-read as an event.
        /// </summary>
        private static readonly Regex TrailingEventPattern = new(
            @", (?<event>(?:scored|out|picked off|caught stealing|was caught stealing)\b.*)$", RegexOptions.Compiled);
        /// <summary>
        /// The extra-innings tiebreaker runner (caveat 28). Matched against the clause with
        /// the leading batter name already removed; the pattern itself cannot tell the two
        /// names apart, which is why <see cref="PlaceRunner"/> strips rather than trusts it.
        /// </summary>
        private static readonly Regex PlacedRunnerPattern = new(
            @"^(?<name>.+?) placed on (?:first|second|third)$", RegexOptions.Compiled);
        /// <summary>The batter out stretching his own hit, in the batter clause (caveat 15).</summary>
        private static readonly Regex ThrownOutStretchingPattern = new(@", out at (?:first|second|third|home)\b", RegexOptions.Compiled);
        // The third form is a runner thrown out on the bases and ruled caught stealing —
        // "out at second p to 1b, picked off, caught stealing", or the same clause without
        // the "picked off," in the middle (caveat 15). It must be spelled out here or the
        // clause falls through to RunnerOutPattern, which counts the out and drops the CS.
        private static readonly Regex CaughtStealingPattern = new(
            @"^" + Name + @" (?:(?:was )?caught stealing|out (?:at (?:first|second|third|home) )?attempting to steal|out at (?:first|second|third|home) .+?, (?:picked off, )?caught stealing)\b",
            RegexOptions.Compiled);
        private static readonly Regex RunnerOutPattern = new(@"^" + Name + @" out (?:at (?:first|second|third|home)\b|on the play)", RegexOptions.Compiled);
        private static readonly Regex PickedOffPattern = new(@"^" + Name + @" picked off\b", RegexOptions.Compiled);
        private static readonly Regex PinchRanPattern = new(@"^(?<name>.+?) pinch ran for (?<for>.+)$", RegexOptions.Compiled);
        private static readonly Regex PinchHitPattern = new(@"^.+? pinch hit for .+$", RegexOptions.Compiled);
        private static readonly Regex FailedPickoffPattern = new(@"Failed pickoff attempt$", RegexOptions.Compiled);
        private static readonly Regex PositionChangePattern = new(@"^.+? to (?:p|c|1b|2b|3b|ss|lf|cf|rf|dh)(?: for .+)?$", RegexOptions.Compiled);
        private static readonly Regex MalformedSubstitutionPattern = new(@"^/\s+for .+$", RegexOptions.Compiled);
    }
}
