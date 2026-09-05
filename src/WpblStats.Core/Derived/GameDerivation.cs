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
/// count is validated against the next play's <c>outs</c> field, and the derived runs
/// that <c>runs_scored</c> counts against <c>runs_scored</c>.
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

    /// <summary>
    /// The roster move a play announces — who is taking which position — or null when the
    /// play announces none. Public so the property test asserting that no announced name
    /// carries an action phrase can ask the parser itself, rather than inferring it from
    /// lines and problems: a woman announced into a position is named long before she has a
    /// stat to her name, and that gap is the hole #147 fell through.
    /// </summary>
    public static (string Name, string Position)? RosterMove(BoxscorePlay play) =>
        Deriver.RosterMove(play);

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

        /// <summary>
        /// Who is on the mound for each team, by provider team id. Tracked rather than
        /// read off the play: the feed's <c>pitcher_name</c> is populated from the
        /// substitution narratives, so a substitution row published with an empty
        /// narrative freezes it on the outgoing pitcher and credits every plate
        /// appearance after it to the wrong arm (caveat 24, #89).
        /// </summary>
        private readonly Dictionary<string, Mound> _mounds = [];

        /// <summary>
        /// Which team each player the boxscore lists belongs to, for attributing a
        /// substitution to a mound — the announcement can come while her own team is
        /// batting, so the clause decides the team and not the play. Includes the players
        /// the feed gave no id (caveat 9): they are on the team all the same, and a
        /// pitching change is not the place to notice their id is missing.
        /// </summary>
        private readonly Dictionary<string, string> _teamOfPlayer = new(StringComparer.Ordinal);

        private BoxscorePlay _play = null!;
        private (int Inning, InningHalf Half)? _half;
        private int _expectedOuts;
        private int _outsThisPlay;
        private int _runsCountedInRunsScoredThisPlay;

        public DerivedGame Run()
        {
            _teams[payload.AwayTeam!.TeamId] = new DerivedTeamTotals { TeamProviderId = payload.AwayTeam.TeamId };
            _teams[payload.HomeTeam!.TeamId] = new DerivedTeamTotals { TeamProviderId = payload.HomeTeam.TeamId };

            foreach (var team in new[] { payload.AwayTeam, payload.HomeTeam })
            {
                var appearanceOrder = team.Players
                    .Where(p => p.Pitching is not null)
                    .OrderBy(p => p.Pitching!.AppearanceOrder)
                    .Select(p => p.Name)
                    .ToList();
                _mounds[team.TeamId] = new Mound
                {
                    AppearanceOrder = appearanceOrder,
                    // The starter, so the mound is never empty while a substitution row is
                    // read: `appear: 1` is the first pitcher the plays name in every
                    // archived game and team-side. A boxscore with no pitching lines at
                    // all leaves it blank, and the first play to need a pitcher seeds it.
                    Pitcher = appearanceOrder.FirstOrDefault() ?? "",
                };
                foreach (var name in team.Players.Select(p => p.Name).Concat(team.UnidentifiedPlayers))
                    _teamOfPlayer.TryAdd(name, team.TeamId);
            }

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
            _runsCountedInRunsScoredThisPlay = 0;

            if (_half != (play.Inning, play.Half))
            {
                _half = (play.Inning, play.Half);
                _expectedOuts = 0;
                _pitcherResponsibleFor.Clear();
                _placedRunners.Clear();
            }
            if (play.Outs != _expectedOuts)
                Problem($"outs field says {play.Outs} but {_expectedOuts} were derived");

            // A row with neither a description nor a batter is not a play the parser
            // failed to read — it is a placeholder the provider opened and never filled,
            // and there is nothing in it to read (caveat 41). Saying so is the difference
            // between a reader being told the feed has a hole in it and being told this
            // site misread something: `dtksss0az7dpa97f` shipped fourteen of these, the
            // whole of New York's 6th and 7th, and reconciliation could only report the
            // team totals they left short.
            //
            // Deliberately narrower than "the narrative is empty". Three archived games
            // carry a single blank narrative on a row that still names the batter at the
            // plate — a baserunning annotation, or the substitution row of #89 — and all
            // three reconcile exactly. Quarantining them would withhold correct lines to
            // report a gap that costs nothing.
            if (play.Narrative.Length == 0 && play.BatterName.Length == 0)
            {
                Problem("the provider published this play with no description and no batter");
                return;
            }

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
                    // otherwise the strikeout is the out. Reaching is not the end of the
                    // clause, though — "struck out swinging, reached first on an error by
                    // c, out at second p to ss" puts her on and then retires her — so the
                    // reaching case goes through the shared guard.
                    if (batterClause.Contains("reached"))
                        ReachedOrRetired(batterClause);
                    else
                        Outs(1);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "groundout" or "flyout" or "lineout" or "popup" or "foul_out":
                    // A sacrifice bunt arrives as a groundout carrying a `SAC` flag rather
                    // than as event_type "sacrifice", which the feed reserves for sacrifice
                    // flies (api-recon caveat 34). The flag exempts the at-bat.
                    //
                    // Read as one of the clause's comma-separated flags rather than as its
                    // ending: the archive has both `grounded out to p, SAC` and `grounded
                    // out to p, SAC, bunt`, and an EndsWith saw only the first. Which flags
                    // trail it — `bunt` here, `RBI` on a hit — is the provider's business
                    // and not something the at-bat rule should depend on.
                    var sacrifice = IsSacrificeFlagged(batterClause);
                    PlateAppearance(atBat: !sacrifice, batterClause);
                    if (sacrifice)
                        Batter().SacrificeHits++;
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
                    // The fielder's choice usually retires a runner, in a trailing clause
                    // of its own — but it can also retire the batter inside her own, which
                    // is the shared guard's shape (caveat 45).
                    ReachedOrRetired(batterClause);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "out" when DoublePlayPattern.IsMatch(batterClause):
                    PlateAppearance(atBat: true, batterClause);
                    Batter().HitIntoDoublePlays++;
                    Outs(1); // The batter; runners out come from the trailing segments.
                    RunnerSegments(segments.Skip(1));
                    break;
                case "out" when BatterInterferencePattern.IsMatch(batterClause):
                    // The batter is out for interfering with the catcher, and it is charged
                    // to her as an at-bat. Its own branch rather than a widening of the
                    // `out at` discriminator below: that one reads *where* a fielder retired
                    // her, and this clause names no base because no throw was made.
                    PlateAppearance(atBat: true, batterClause);
                    Outs(1);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "out" when IsBattingOut(batterClause):
                    // The batter herself retired on the play — "Skylar Kaplan out at first
                    // 1b to p" (#101). It is an ordinary plate appearance wearing the
                    // clause the action-phrase guard distrusts, so it has to be routed
                    // here rather than falling into the baserunning branch below, which
                    // counts the out and credits nobody's at-bat.
                    PlateAppearance(atBat: true, batterClause);
                    Outs(1);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "out" or "stolen_base" or "caught_stealing" or "wild_pitch" or "passed_ball":
                    // Pure baserunning entries: every clause is a runner clause.
                    RunnerSegments(segments);
                    break;
                case "unknown" when PlacedRunnerPattern.IsMatch(batterClause):
                    PlaceRunner(batterClause);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "unknown" when CatchersInterferencePattern.IsMatch(batterClause):
                    // The batter is awarded first for the catcher's interference. Not an
                    // at-bat and not a walk — the only batting counter it moves is the
                    // plate appearance — but she is on, and on somebody's account: without
                    // the `Reached` the run she goes on to score has no responsible pitcher
                    // and says so in the reader's face (`aqe6d881m2xt0khm`, seq 53 and 56).
                    PlateAppearance(atBat: false, batterClause);
                    Reached(play.BatterName);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "unknown" when ReachedOnAFieldingMisplayPattern.IsMatch(batterClause):
                    // A fielder muffed it and the batter is standing on a bag nobody gave
                    // her: a plate appearance, a runner on somebody's account, and — unless
                    // she gave herself up to put one there — an at-bat charged, because she
                    // was not awarded the base and nothing else exempts it.
                    //
                    // The dropped-third-strike form of the same sentence — "struck out
                    // swinging, reached first on a wild pitch" — cannot arrive here
                    // whatever this pattern admits: the feed types it `strikeout` and the
                    // case above claims it on the event type alone (caveat 44).
                    //
                    // Caveat 34's second shape is the exemption: the `SAC` flag rides a
                    // clause that puts the batter *on* rather than one that retires her —
                    // "Suzu Narasaki reached first on an error by 3b, SAC"
                    // (`oozmyb0viot6et3k`, seq 36). She laid the bunt down, the third
                    // baseman threw it away, and official scoring credits the sacrifice and
                    // charges no at-bat all the same: the sacrifice is earned by giving
                    // herself up, not by being retired. Read as a plain reach-on-misplay it
                    // charged the at-bat her line exempts and left the sacrifice hit
                    // uncounted (AB 2v1, SH 0v1).
                    //
                    // The flag is the same flag, so it is read with the same helper rather
                    // than with an `EndsWith` — the reason is written out at the groundout
                    // branch above and applies verbatim here.
                    //
                    // A sacrifice *fly* cannot arrive down this branch, so the credit is an
                    // SH unconditionally. Not because the rules forbid it — a dropped fly
                    // that scores the runner anyway is still a sacrifice fly — but because
                    // the feed does not spell one this way: surveyed across the whole
                    // Archive, `SAC` appears only on `grounded out to p/c` (with or without
                    // a trailing `bunt`) and on this one clause, and every sacrifice fly the
                    // provider has ever sent arrived as event_type `sacrifice`, which has
                    // its own branch and reads the word "fly" out of the narrative. If that
                    // ever changes the game will disagree by SF and SH in opposite
                    // directions, which names the play and is not a silent wrong number.
                    var sacrificeBunt = IsSacrificeFlagged(batterClause);
                    PlateAppearance(atBat: !sacrificeBunt, batterClause);
                    if (sacrificeBunt)
                        Batter().SacrificeHits++;
                    Reached(play.BatterName);
                    RunnerSegments(segments.Skip(1));
                    break;
                case "unknown" when IsInfieldFly(batterClause):
                    // The infield fly rule: the umpire calls the batter out the moment the
                    // ball goes up, caught or dropped, so the call *is* the out and there
                    // is nothing else in the clause to read. The feed types it `unknown`
                    // rather than as the popup it plainly looks like (caveat 50), which is
                    // why it needs a guard here at all — as `popup` it would have gone
                    // through the ordinary batting-out branch and never been noticed.
                    //
                    // An at-bat and one out, which is what the feed's own `outs` field
                    // says: 1 at this play and 2 at the next. Last of the `unknown` guards
                    // that claim a batter's clause, so the three above it keep whatever
                    // they already claim — the shapes are disjoint today, and an ordering
                    // that only works while they are disjoint is not one to rely on.
                    //
                    // The trailing segments are handed on rather than assumed absent.
                    // `v4tqgh11vbo55wl3` seq 43 has none, but an infield fly is called
                    // with runners on by definition, and the day one of them is doubled
                    // off the clause that says so arrives exactly where every other
                    // runner's does.
                    PlateAppearance(atBat: true, batterClause);
                    Outs(1);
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

            // The provider counts the narrative's `scored` clauses literally, so a run
            // whose clause lacks the verb — a home-run batter's own trip, a bare `stole
            // home` — is not in the field (docs/api-recon.md caveat 14). Only the runs it
            // does count are tallied here, so the comparison is like with like.
            if (_runsCountedInRunsScoredThisPlay != play.RunsScored)
                Problem($"runs_scored says {play.RunsScored} but {_runsCountedInRunsScoredThisPlay} runs bearing a 'scored' clause were derived");

            _expectedOuts += _outsThisPlay;
            if (_expectedOuts > 3)
                Problem($"derived outs reached {_expectedOuts}");

            // Applied after the play's own stats. A roster move is a play of its own, so
            // nothing on this play depends on the order; what does depend on it is that the
            // change takes effect from the next play, which is how the feed's own
            // pitcher_name reads it (it turns over on the row after the change).
            ApplyRosterMove();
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
                ScoreRun(_play.BatterName, PitcherOnTheMound(), unearned: batterClause.Contains("unearned"), countedInRunsScored: false);
            }
            else
            {
                // The hit stands whether or not she was then retired stretching it.
                ReachedOrRetired(batterClause);
            }
        }

        /// <summary>
        /// Puts the batter on, unless her own clause goes on to retire her: "Maggie Foxx
        /// singled down the lf line, out at second lf to ss" is a hit and an out in one
        /// batter clause, rather than in the trailing runner clause an out would normally
        /// arrive in (caveat 15). Missing the out leaves the half-inning an out short for
        /// every play after it.
        /// </summary>
        /// <remarks>
        /// One guard rather than a copy per branch: the feed has now put this shape on
        /// four of the event types that put a batter on — `single` and `double` (caveat
        /// 15), `strikeout` on a dropped third strike (caveat 44), and `fielders_choice`
        /// (caveat 45) — and scanning the archive says those four are the whole
        /// population. A fifth routes through here rather than growing its own copy.
        /// </remarks>
        private void ReachedOrRetired(string batterClause)
        {
            if (ThrownOutStretchingPattern.IsMatch(batterClause))
                Outs(1);
            else
                Reached(_play.BatterName);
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
            _pitcherResponsibleFor[runner] = PitcherOnTheMound();
            _placedRunners.Add(runner);
        }

        /// <summary>
        /// Whether an <c>out</c> play's leading clause retires the batter rather than a
        /// runner. The discriminator is the clause's own: a batting out opens the
        /// narrative and names the batter, while a baserunning out trails a clause of the
        /// batter's and names somebody else ("Andreanne Leblanc reached on a fielder's
        /// choice; Jill Albayati out at third p to ss to 3b"). Both shapes carry the
        /// action phrase <c>out at</c>, which is why the name guard alone cannot tell them
        /// apart — it says where a name ends, not whose stat the clause is (#101). A
        /// runner ruled caught stealing is excluded outright: that is never a plate
        /// appearance whoever the clause names, and it has a branch of its own.
        /// </summary>
        /// <summary>
        /// Whether an <c>unknown</c> play's leading clause is an infield fly called on the
        /// batter — "Diana Ibarra infield fly to ss" (caveat 50). Discriminated the way
        /// <see cref="IsBattingOut"/> is, on the play's own <c>batter_name</c> opening the
        /// clause: the phrase says what shape the clause is and never whose stat it is, and
        /// a fly ball is exactly the thing a runner's clause is written about ("… advanced
        /// to third on the fly"). Asking equality with the batter's name is what stops this
        /// charging her a second plate appearance off a clause that is somebody else's.
        /// </summary>
        private bool IsInfieldFly(string batterClause) =>
            batterClause.StartsWith(_play.BatterName + " ", StringComparison.Ordinal)
            && InfieldFlyPattern.IsMatch(batterClause[(_play.BatterName.Length + 1)..]);

        private bool IsBattingOut(string batterClause) =>
            batterClause.StartsWith(_play.BatterName + " ", StringComparison.Ordinal)
            && BattingOutPattern.IsMatch(batterClause[(_play.BatterName.Length + 1)..])
            && !CaughtStealingPattern.IsMatch(batterClause);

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
                // Both shapes score a run; they differ only in whether the provider counts
                // it, which is the verb and nothing else (caveat 14). The scored-clause
                // form is tested first so that a clause carrying both words cannot fall to
                // the bare branch and go uncounted.
                if (StoleAndScoredPattern.IsMatch(segment))
                    // "Jua Park stole third, scored on an error by c, unearned" — the
                    // clause says `scored`, so runs_scored counts the run even though it
                    // is neither batted in nor earned (caveat 15).
                    ScoreRun(name, ResponsiblePitcher(name), unearned: segment.Contains("unearned"), countedInRunsScored: true);
                else if (stole.Groups["base"].Value == "home")
                    // "Beth Greenwood stole home." — a run the narrative spells without
                    // the word `scored`, so runs_scored is 0 on the play that scores it,
                    // exactly as it is for a home-run batter's own trip (caveat 14).
                    ScoreRun(name, ResponsiblePitcher(name), unearned: segment.Contains("unearned"), countedInRunsScored: false);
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
                else if (!_teamOfPlayer.ContainsKey(advanced.Groups["name"].Value))
                    // The one way out of this grammar with no report at the end of it, and
                    // it is this branch and only this branch. Every other arm records
                    // something, so a clause none of them recognizes reaches the `else`
                    // below and is named; an advancement carrying no trailing event records
                    // nothing by design — it is the correct reading of "Jua Park advanced
                    // to second on a wild pitch" — so a clause it matches wrongly is
                    // swallowed whole and leaves not one trace anywhere.
                    //
                    // That is how `awbrugq1q63c3uph` seq 8 came to show as "cause not
                    // established": with no batter branch claiming it, the whole of
                    // "Ashton Lansdell reached first on a dropped fly by cf, advanced to
                    // second on the error" was read as a runner called "Ashton Lansdell
                    // reached first on a dropped fly by cf," advancing, and the plate
                    // appearance, the at-bat and the batter faced simply never happened
                    // (caveat 49). The pattern above now claims that clause, but the next
                    // novel phrasing would have gone the same way.
                    //
                    // The check is the weakest one that catches it: an advancement records
                    // nothing, so it needs the name for nothing, so the name may as well
                    // be held to being somebody in this game — either team, the players
                    // the feed gave no id included. A phantom is by construction a clause
                    // with the grammar's own words in it, so it is never a name. Nothing
                    // in the whole Archive trips it (checked 2026-09-05, every snapshot of
                    // every game, not only the newest of each), and this site's own
                    // misreading is what it says, so it is worded into the family the
                    // release gate blocks on — the same sentence a phantom refused at the
                    // mound gets, with the clause it was cut out of quoted for the same
                    // reason (#147, #148 §3).
                    Problem($"'{advanced.Groups["name"].Value}' was read as a runner advancing "
                        + $"but is on neither roster — read from the play description '{_play.Narrative}'");
            }
            else if (Match(segment, ScoredPattern) is { } scored)
            {
                var name = scored.Groups["name"].Value;
                ScoreRun(name, ResponsiblePitcher(name), unearned: scored.Groups["rest"].Value.Contains("unearned"), countedInRunsScored: true);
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
                || DroppedFoulBallPattern.IsMatch(segment)
                || PinchHitPattern.IsMatch(segment)
                || RosterMove(_play) is not null
                || MalformedRosterMovePattern.IsMatch(segment))
            {
                // Roster moves carry no stats. The malformed "/  for X." form is the
                // provider's, not ours (caveat 1). Advancements are handled above.
                //
                // The roster move is recognized off the play rather than off this clause,
                // and the two are the same string: a play that announces one has only ever
                // the one clause, which is what makes it a roster move at all (#147).
                //
                // A dropped foul ball carries nothing either, and it is worth saying why
                // rather than filing it under "no stats" with the rest. It retires nobody,
                // and — unlike every other clause in this method — it does not end the
                // plate appearance: `Ashton Lansdell Dropped foul ball, E3` is seq 45 of
                // `v4tqgh11vbo55wl3` and Lansdell strikes out at seq 46, in the at-bat this
                // row is the middle of (caveat 50). Counting a plate appearance here would
                // charge her twice for one trip. The `E3` is the first baseman's error, and
                // errors are the box score's to report and never this parser's: fielding is
                // taken rather than derived, so there is no fielding line here to move.
            }
            else if (DoubledPhrasePattern.IsMatch(segment))
            {
                // "Samaria Benitez Samaria Benitez" — a clause the provider published with
                // its verb gone and the name printed twice where the sentence should have
                // been (caveat 46). Reported apart from an unrecognized clause because the
                // two say opposite things about whose defect it is: an unrecognized clause
                // is a form this parser has not learned, and this one is not a form at all.
                //
                // Whatever the clause recorded stays unrecorded. `mksw641s8uwrx6vp` reads
                // like a run — the play carries `2 RBI` against a single `scored` clause,
                // and everything reconciles if this one is `Samaria Benitez scored` — but
                // deriving that reads a run out of an RBI count, which is correcting the
                // feed rather than explaining it (ADR-0005).
                Problem($"the provider published a corrupted clause '{segment}' — a name repeated with no verb");
            }
            else
            {
                Problem($"unrecognized narrative clause '{segment}'");
            }
        }

        private void ScoreRun(string scorer, string? responsiblePitcher, bool unearned, bool countedInRunsScored)
        {
            BattingFor(scorer).Runs++;
            Team().Runs++;
            if (countedInRunsScored)
                _runsCountedInRunsScoredThisPlay++;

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
            _pitcherResponsibleFor[runner] = PitcherOnTheMound();
            // Reaching on her own retires any placement: she is this pitcher's runner now.
            _placedRunners.Remove(runner);
        }

        private void Outs(int outs)
        {
            _outsThisPlay += outs;
            Pitcher().Outs += outs;
        }

        /// <summary>
        /// The roster move a play announces, or null when it announces none. See
        /// <see cref="GameDerivation.RosterMove"/>, which is this and is what a caller
        /// outside the parse should ask.
        /// </summary>
        public static (string Name, string Position)? RosterMove(BoxscorePlay play)
        {
            // Asked of the play and not of a clause, which is the whole of #147. A fielding
            // credit's last token is drawn from the same position vocabulary a roster move
            // ends on, so `… out at home c to p` is character for character the tail of
            // `Katherine Murphy to lf` and no clause can tell the two apart. The play can:
            // caveat 1 has roster moves as plays of their own — event_type unknown, one
            // clause, no pitch annotation — and never as a trailing clause of a batter's
            // play, which holds for all 127 of them in the Archive (checked 2026-08-18).
            // It is #101's positional discriminator a level up: the clause says what shape
            // it is, and the play says whose.
            if (play.EventType != "unknown"
                || play.Narrative.Contains("; ", StringComparison.Ordinal)
                || PitchAnnotationPattern.IsMatch(play.Narrative))
                return null;

            // TrimEnd('.') for the same reason SplitSegments does it: the final period is
            // presentation, and this is asked of the narrative rather than of the clause
            // list precisely because a roster move has only ever the one clause.
            var match = RosterMovePattern.Match(play.Narrative.TrimEnd('.'));
            return match.Success
                ? (match.Groups["name"].Value, match.Groups["position"].Value)
                : null;
        }

        /// <summary>
        /// Reads the play's roster move, if it has one, for what it does to the mound.
        /// Two forms matter. <c>"X to p"</c> (with or without <c>" for Y"</c>) names the
        /// incoming pitcher outright. <c>"X to cf"</c> vacates the mound when X is the one
        /// standing on it — a pitcher cannot move to centre field and keep pitching — and
        /// leaves nobody named, which is the shape a substitution row published with an
        /// empty narrative leaves behind. Everything else is a roster move with no
        /// bearing on who is pitching: <c>"Jordan Eyster to lf for Rosi del Castillo"</c>
        /// takes del Castillo out of left field, not off the mound.
        /// </summary>
        private void ApplyRosterMove()
        {
            if (RosterMove(_play) is not { } move)
                return;

            var (name, position) = move;
            if (position != "p")
            {
                // Whose mound this is needs no roster: the clause matters only if it
                // names the woman already tracked as pitching, and that is a string
                // comparison against the same string she is tracked under. Going
                // through the roster instead would let a name the feed has corrupted
                // (caveat 7) fail to vacate silently.
                foreach (var vacated in _mounds.Values.Where(m => m.Pitcher == name))
                    vacated.Vacated = true;
                return;
            }

            // An incoming pitcher is nobody yet, so this one does need the roster —
            // and it needs it because the announcement can come while her own team is
            // batting, which makes the clause decide the team rather than the play.
            if (!_teamOfPlayer.TryGetValue(name, out var teamId))
            {
                // The narrative travels with the name, and it is not decoration: a name this
                // parser invented differs from the clause it was cut out of by a few
                // characters, and those characters are the defect — `… out at home c` against
                // `… out at home c to p` is the whole of #147, cause and fix location in five
                // of them. Without it a reader (or an unattended investigation, which has no
                // way to search the Archive — deploy/MONITORING.md) is handed a name that is
                // obviously nonsense and nothing to say what produced it. Verbatim, untrimmed:
                // it is evidence.
                Problem($"'{name}' was announced as pitcher but is on neither roster "
                    + $"— read from the play description '{_play.Narrative}'");
                return;
            }

            // Assigning unconditionally is what makes the feed's habit of repeating a
            // change harmless ("Rosi del Castillo to p." on the row after "Rosi del
            // Castillo to p for Niki Eckert."): the second row names the pitcher
            // already on the mound, and reading it as a new arrival would ask the
            // appearance order for a successor nobody sent for.
            var mound = _mounds[teamId];
            mound.Pitcher = name;
            mound.Vacated = false;
        }

        /// <summary>
        /// Who this play's plate appearances belong to — the woman standing on the mound,
        /// which is not the "pitcher of record" of caveat 25 (that is the win/loss
        /// decision, and nothing here reads it). She is resolved as late as possible — a
        /// mound vacated in one substitution row is routinely filled by a later one before
        /// anybody bats — so the appearance order is only consulted when a stat is about
        /// to be recorded and no narrative has named a successor.
        /// </summary>
        private string PitcherOnTheMound()
        {
            var mound = _mounds[FieldingTeamId()];
            if (mound.Pitcher.Length == 0)
            {
                // Only reachable when the boxscore lists no pitching lines to seed from.
                mound.Pitcher = _play.PitcherName;
            }
            else if (mound.Vacated)
            {
                // Nobody left is a problem rather than a fallback: the innings belong to
                // someone, and leaving them on a woman the narrative has just put in
                // centre field would be a wrong number published quietly.
                if (mound.Successor() is { } successor)
                    mound.Pitcher = successor;
                else
                    Problem($"{mound.Pitcher} left the mound and neither the plays nor the appearance order name her successor");
            }

            // Settling the question is what the resolution above is: the mound keeps
            // whoever it lands on, so asking twice within a play cannot answer differently.
            mound.Vacated = false;
            return mound.Pitcher;
        }

        private DerivedBattingStats Batter() => BattingFor(_play.BatterName);

        private DerivedBattingStats BattingFor(string name)
        {
            var key = (_play.BattingTeamId, name);
            if (!_batting.TryGetValue(key, out var stats))
                _batting[key] = stats = new DerivedBattingStats { TeamProviderId = _play.BattingTeamId, PlayerName = name };
            return stats;
        }

        private DerivedPitchingStats Pitcher() => PitchingFor(PitcherOnTheMound());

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

        /// <summary>
        /// The number is the feed's own <c>sequence</c> for the play, not its position in the
        /// half-inning or on a box-score page — so it says "seq" out loud. A reason reading
        /// "Play 71 (top 5)" was followed positionally, landed on a different play, and made
        /// the site and the report look like they contradicted each other (issue #153,
        /// api-recon.md caveat 40): match one of these by sequence or by the quoted clause,
        /// never by counting plays down the page.
        /// </summary>
        private void Problem(string message) =>
            _problems.Add(
                $"Play seq {_play.Sequence} ({(_play.Half == InningHalf.Top ? "top" : "bottom")} {_play.Inning}): {message}");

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
        /// Whether a batting-out clause carries the provider's `SAC` flag. Matched as a
        /// whole comma-separated flag so it cannot be answered by a fielding credit or a
        /// name that happens to contain the letters, and so the flags that may trail it do
        /// not have to be enumerated (caveat 34).
        /// </summary>
        private static bool IsSacrificeFlagged(string batterClause) =>
            batterClause.Split(", ").Any(flag => flag == "SAC");

        /// <summary>
        /// The "(2-1 BSB)" count-and-pitches annotation anywhere in a narrative. Unanchored
        /// on purpose: it is asked as "was a pitch thrown on this play", which is one of the
        /// three things that separate a roster move from a batter's play (caveat 1).
        /// </summary>
        private static readonly Regex PitchAnnotationPattern = new(@"\(\d+-\d+[^)]*\)", RegexOptions.Compiled);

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
        /// <summary>
        /// The batter put on by a fielder's misplay, on a play the feed types
        /// <c>unknown</c>. Two alternatives, and the first is the structural one: a clause
        /// that names <em>which base the batter reached</em> is the batter's clause and
        /// puts her on, whatever the misplay is called. Enumerating the names instead is
        /// how <c>awbrugq1q63c3uph</c> seq 8 went unread — <c>reached first on a dropped
        /// fly by cf</c> carries no <c>error</c> for the second alternative to find, and
        /// nothing else claimed it either (caveat 49).
        ///
        /// The named base is what keeps the first alternative from being a catch-all. The
        /// two other things a batter reaches on say <c>reached on …</c> with no base in
        /// front of it — a fielder's choice, which has an event type of its own, and
        /// catcher's interference, which is not an at-bat and is claimed by the case above
        /// this one — so a base named after <c>reached</c> is precisely the shape that
        /// means a fielder muffed it. The trade is deliberate and it is the wide side:
        /// admitting a misplay this parser has not seen a name for charges the at-bat the
        /// official line charges anyway, while a pattern narrow enough to miss it charges
        /// nothing to nobody, which is the failure this one was written for.
        ///
        /// The second alternative is the original error wording kept whole. No archived
        /// error clause omits the base, so it buys no archived play today; it costs
        /// nothing and the pattern was written without a base for a reason nobody recorded.
        ///
        /// Neither alternative reads a name. The batter is the play's <c>batter_name</c>
        /// and all this decides is whether the clause is hers, so the lazy group in front
        /// of <c>reached</c> can invent nobody however far it runs.
        /// </summary>
        private static readonly Regex ReachedOnAFieldingMisplayPattern = new(
            @"^.+? reached (?:(?:first|second|third|home) on\b|(?:\w+ )?on an? (?:\w+ )?error\b)",
            RegexOptions.Compiled);
        /// <summary>
        /// The two interference calls, which the feed spells in the batter's clause and
        /// types differently from each other: batter's interference arrives as event_type
        /// <c>out</c> and catcher's as <c>unknown</c>, alongside the substitutions. They are
        /// opposites in the box — one retires the batter and charges her an at-bat, the
        /// other puts her on and charges her nothing — so they get a branch each rather
        /// than one pattern spelling "interference".
        /// </summary>
        private static readonly Regex BatterInterferencePattern = new(@"^.+? out on batter's interference\b", RegexOptions.Compiled);
        private static readonly Regex CatchersInterferencePattern = new(@"^.+? reached on catcher's interference\b", RegexOptions.Compiled);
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
        /// <summary>
        /// What is left of a batting out once the batter's own name is off the front —
        /// "out at first ss to 2b" (#101). Matched against the remainder rather than
        /// through <see cref="Name"/> because the name is known here: it is the play's
        /// <c>batter_name</c>, and equality with it is the discriminator. Deliberately
        /// narrower than <see cref="RunnerOutPattern"/>: "out on the play" is only ever a
        /// double play's second out, which arrives as a trailing clause behind a leading
        /// one the double-play branch has already claimed, so admitting it here would buy
        /// no archived play and risk charging a phantom plate appearance the day the
        /// provider publishes that out as a row of its own.
        /// </summary>
        private static readonly Regex BattingOutPattern = new(
            @"^out at (?:first|second|third|home)\b", RegexOptions.Compiled);
        /// <summary>
        /// What is left of an infield fly once the batter's own name is off the front —
        /// "infield fly to ss" (caveat 50). Anchored at the head and open at the tail, and
        /// both halves of that are deliberate. The head is what says whose clause this is,
        /// so nothing may precede the phrase. The tail is the provider's own decoration —
        /// which fielder was under it, and any flag it chooses to hang there — and the
        /// at-bat rule does not depend on it, the same argument caveat 34 settled for `SAC`.
        ///
        /// One archived clause is behind this and the rarity cuts the way it does for
        /// <see cref="DoubledPhrasePattern"/> and <see cref="BattingOutPattern"/>: narrow,
        /// because a shape seen once says nothing about the shapes around it. Spelling it
        /// as, say, "infield fly" anywhere in the clause would swallow a dropped one the
        /// day the feed writes the two events into a single clause the way it does for a
        /// hit stretched into an out (caveat 15) — and that clause needs a branch, not this
        /// one's silence. Unrecognized is the right answer to a shape nobody has read yet.
        /// </summary>
        private static readonly Regex InfieldFlyPattern = new(@"^infield fly\b", RegexOptions.Compiled);
        /// <summary>
        /// A foul pop dropped for an error, which retires nobody and ends nothing —
        /// "Ashton Lansdell Dropped foul ball, E3 (0-0)" (caveat 50). The capital D
        /// mid-clause is the feed's own, exactly as in `Failed pickoff attempt`, and it is
        /// matched verbatim rather than case-insensitively for the same reason: what the
        /// provider actually publishes is the only thing worth recognizing, and a clause it
        /// spells some third way is a shape this parser has not read.
        ///
        /// A name must precede it, so the phrase alone is not a clause, but the name is not
        /// checked against the play's <c>batter_name</c> the way <see cref="IsInfieldFly"/>
        /// checks its own: nothing here turns on whose clause it is, because the branch
        /// records nothing for anybody. Unanchored at the tail because this one is read off
        /// an <c>unknown</c> play's raw segment, pitch annotation and all.
        /// </summary>
        private static readonly Regex DroppedFoulBallPattern = new(@"^.+ Dropped foul ball\b", RegexOptions.Compiled);
        private static readonly Regex RunnerOutPattern = new(@"^" + Name + @" out (?:at (?:first|second|third|home)\b|on the play)", RegexOptions.Compiled);
        private static readonly Regex PickedOffPattern = new(@"^" + Name + @" picked off\b", RegexOptions.Compiled);
        private static readonly Regex PinchRanPattern = new(@"^(?<name>.+?) pinch ran for (?<for>.+)$", RegexOptions.Compiled);
        private static readonly Regex PinchHitPattern = new(@"^.+? pinch hit for .+$", RegexOptions.Compiled);
        private static readonly Regex FailedPickoffPattern = new(@"Failed pickoff attempt$", RegexOptions.Compiled);
        /// <summary>
        /// A roster move: who is taking which position, and whom from. It carries no
        /// stats, but it is the only record of a pitching change — see
        /// <see cref="ApplyRosterMove"/> for the two forms that move the mound.
        ///
        /// It opens with the shared <see cref="Name"/> guard for the same reason every
        /// runner pattern does, and it is the one pattern #79 left without one: a name that
        /// spans <c>advanced to</c> or <c>out at</c> is not a name, wherever it is read.
        /// That is the structural backstop behind the whole-narrative test in
        /// <see cref="RosterMove"/> rather than a substitute for it — the guard says where a
        /// name ends, never whose clause it is.
        /// </summary>
        private static readonly Regex RosterMovePattern = new(
            @"^" + Name + @" to (?<position>p|c|1b|2b|3b|ss|lf|cf|rf|dh)(?: for .+)?$", RegexOptions.Compiled);

        private static readonly Regex MalformedRosterMovePattern = new(@"^/\s+for .+$", RegexOptions.Compiled);

        /// <summary>
        /// A clause that is one phrase printed twice and nothing else — the corrupted form
        /// of caveat 46. Deliberately this narrow: a clause the parser cannot read is
        /// normally a grammar it has not learned yet, and every previous one has been, so
        /// the only shape allowed to be called the provider's is one that no clause of the
        /// grammar could ever take.
        /// </summary>
        private static readonly Regex DoubledPhrasePattern = new(@"^(?<phrase>.+) \k<phrase>$", RegexOptions.Compiled);
    }

    /// <summary>
    /// One team's mound: who is on it, whether the last thing the narrative said about her
    /// was that she left it, and the order the boxscore expects her team's pitchers in.
    /// Vacated is not the same as unknown — an empty <see cref="Pitcher"/> means the
    /// boxscore listed nobody to start, while a vacated one is a name still needed to ask
    /// <see cref="Successor"/> who comes next.
    /// </summary>
    private sealed class Mound
    {
        /// <summary>
        /// The team's pitchers in <c>appear</c> order (caveat 29): an appearance index
        /// rather than a count, reproducing the order they take the mound, and including
        /// arms who faced nobody. A pitcher the feed gave no id is missing from it — the
        /// payload keeps only her name (caveat 9) — which costs nothing, because a stat
        /// line with no id quarantines the whole game on its own account anyway.
        /// </summary>
        public required List<string> AppearanceOrder { get; init; }

        public string Pitcher { get; set; } = "";
        public bool Vacated { get; set; }

        /// <summary>
        /// Who follows the pitcher currently tracked, or null when the order does not say —
        /// which is the whole of what <c>appear</c> is allowed to decide. It answers "who
        /// is next" and never "who pitched", so a narrative that names a pitcher outright
        /// overrides it — and is not checked against it. #89 asked for a discrepancy when
        /// a named pitcher is not the one <c>appear</c> expects; the archive disproves that
        /// rule. The last play of `8alsgvzc90ypwphl` is `Maggie Fox to p.`, an
        /// <c>appear: 2</c> arm returning after the <c>appear: 3</c> one, in a game that
        /// reconciles exactly. Only the fallback is held to the order, because only the
        /// fallback is derived from it.
        /// </summary>
        public string? Successor()
        {
            var index = AppearanceOrder.IndexOf(Pitcher);
            return index >= 0 && index + 1 < AppearanceOrder.Count ? AppearanceOrder[index + 1] : null;
        }
    }
}
