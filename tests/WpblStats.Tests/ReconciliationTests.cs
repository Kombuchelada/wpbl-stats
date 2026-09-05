using System.Text.RegularExpressions;
using WpblStats.Core.Curation;
using WpblStats.Core.Derived;
using WpblStats.Core.Presto;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The seam-2 reconciliation suite: raw boxscore payload → derived stat lines, no HTTP,
/// no database. For every archived final game, play-by-play-derived totals must equal the
/// official boxscore's — and where they do not, the disagreement must not be one this site
/// is responsible for.
///
/// That second clause is the release gate as of ADR-0011, and it is narrower than the one
/// it replaces. What the gate is for is catching a parser regression against real Archive
/// data, and a defect in the league's feed is not one — it blocked deploys for days
/// (#161) while being unfixable from here. So a disagreement <c>QuarantineCauses</c>
/// attributes to this site's own reading fails the gate, and everything else passes and is
/// reported instead.
/// </summary>
public sealed class ReconciliationTests
{
    public static TheoryData<string> FinalSnapshots => ArchiveBoxscores.FinalSnapshotPaths();

    [Theory]
    [MemberData(nameof(FinalSnapshots))]
    public void EveryArchivedFinalGame_HasNoDisagreementThisSiteIsResponsibleFor(string path)
    {
        var payload = ArchiveBoxscores.Load(path);
        var report = Reconciliation.Reconcile(payload);
        var reasons = report.Discrepancies.Select(d => d.Description).ToList();

        // Scrutiny before exemption, and it does not depend on anything below letting the
        // game through. Both defects are counted off the payload rather than read out of
        // the parser: a gate that asked the parser which plays it had given up on would
        // excuse whatever the parser decided to give up on, and what excuses these two
        // games at all is that the defect is visible in the bytes the league published —
        // an empty play row (caveat 41, `dtksss0az7dpa97f`) and a clause printed as a name
        // twice with its verb gone (caveat 46, `mksw641s8uwrx6vp`).
        //
        // Asserted on every game and not just those two, which is what it buys: equality
        // in both directions catches a parser that reports a defect the payload does not
        // hold as loudly as one that misses a defect it does. It also needs no list of
        // game ids and no pruning — the day the provider fills the rows in or republishes
        // the play, the newest snapshot counts zero and the assertion follows it.
        var hollow = HollowPlays(payload);
        var corrupted = CorruptedClauses(payload);
        Assert.Equal(hollow, reasons.Count(r => r.Contains(NoDescription)));
        Assert.Equal(corrupted, reasons.Count(r => r.Contains(QuarantineCauses.CorruptedClause)));

        // The gate proper (ADR-0011, decision four). Three reason strings are this site
        // saying in its own words that it misread a play — a name read out of a clause
        // that is on no roster, one refused at the mound, and a player credited with a
        // game the box score does not list her in — and those are what a deploy is blocked
        // on, because those are what a commit here can fix.
        //
        // Everything else passes, including a bare `derived 9, boxscore 6` (decision
        // five). That shape is roughly half of real disagreements and was all twelve of
        // `qik38y6p8336rqzc`'s, so failing closed on it would leave this exactly as
        // blocking as the gate it replaces. It becomes a nightly-sweep finding instead
        // (#169): being told and being stopped are separated here on purpose, and the cost
        // is written down — a parser bug that surfaces only as a bare mismatch now ships,
        // and the sweep is the only thing that says so.
        var ours = report.Discrepancies
            .Where(d => QuarantineCauses.AttributionOfShape(d.Description) is Attribution.ThisSite)
            .ToList();

        Assert.True(ours.Count == 0,
            $"{Path.GetFileName(path)} disagrees for a reason this site is responsible for:\n"
                + string.Join("\n", ours));

        if (report.IsClean)
            return;

        // Exempt from *clean*, never from scrutiny. The game has just passed a gate it did
        // not reconcile against, so what is left to check is that blaming the league is
        // something the league's own bytes bear out — otherwise "the feed did it" is the
        // cheapest way to make this job green, and it is a sentence a reader is given.
        //
        // The evidence is counted off the payload, never off the parser, and that is the
        // whole of the guard: an empty play row, a clause printed as a name twice with its
        // verb gone, or a box score player carrying a stat line with no id to key her on.
        // Each is visible in what the provider published, so none of them can be conjured
        // by this site misreading a play. A feed-attributed shape with nothing behind it
        // is this site blaming the provider for its own defect, and it fails here.
        //
        // It also fails on the day somebody adds a fourth feed cause to `QuarantineCauses`
        // without a detector to go with it, which is deliberate: that is the moment the
        // exemption would stop being evidence-backed, and it should be loud.
        var blamedOnTheFeed = report.Discrepancies
            .Any(d => QuarantineCauses.AttributionOfShape(d.Description) is Attribution.TheFeed);

        if (!blamedOnTheFeed)
        {
            // Nothing supports blaming anybody, so the reader must be told exactly that
            // rather than handed a culprit — the bare-comparison half of decision five.
            Assert.Equal(Attribution.Unattributed, QuarantineCauses.AttributionOf(payload.GameId, reasons));
            return;
        }

        Assert.True(hollow + corrupted + UnidentifiedPlayers(payload) > 0,
            $"{Path.GetFileName(path)} is excused as the league's defect, but the payload holds "
                + $"no empty play, no corrupted clause and no unidentified player:\n"
                + string.Join("\n", reasons));

        // And the sentence the reader actually gets has to agree with the shapes it was
        // built from. Only a curated note can break this — classification cannot disagree
        // with itself — which is precisely the case worth pinning: a note is the one place
        // a person can put a cause into the site by hand, and it must not overclaim.
        Assert.Equal(Attribution.TheFeed, QuarantineCauses.AttributionOf(payload.GameId, reasons));
    }

    /// <summary>
    /// Players the box score gives a stat line and no identifier — caveat 24's shape, read
    /// off the payload for the same reason <see cref="HollowPlays"/> is: it is evidence the
    /// provider left, not something this site's reading of a play could invent.
    /// </summary>
    private static int UnidentifiedPlayers(BoxscorePayload payload) =>
        new[] { payload.AwayTeam, payload.HomeTeam }.Sum(t => t?.UnidentifiedPlayers.Count ?? 0);

    /// <summary>
    /// The wording <c>GameDerivation</c> reports an empty play with, quoted once so the
    /// two files that read it fail together rather than one of them going quiet.
    /// </summary>
    private const string NoDescription = "no description and no batter";

    /// <summary>
    /// Plays the provider published with nothing in them — no narrative and no batter.
    /// The same test <c>GameDerivation</c> applies, restated here on purpose: a gate that
    /// asked the parser which plays it had given up on would excuse whatever the parser
    /// decided to give up on.
    /// </summary>
    private static int HollowPlays(BoxscorePayload payload) =>
        payload.Plays.Count(p => p.Narrative.Length == 0 && p.BatterName.Length == 0);

    /// <summary>
    /// Clauses the provider published as one phrase printed twice — caveat 46 — restated
    /// here away from the parser for the same reason <see cref="HollowPlays"/> is: a gate
    /// that asked the parser which clauses it had excused would excuse whatever the parser
    /// decided to.
    /// </summary>
    private static int CorruptedClauses(BoxscorePayload payload) =>
        payload.Plays
            .SelectMany(p => p.Narrative.TrimEnd('.').Split("; "))
            .Count(clause => DoubledPhrase.IsMatch(clause.Trim()));

    private static readonly Regex DoubledPhrase = new(@"^(?<phrase>.+) \k<phrase>$");

    [Fact]
    public void ThePlaysTheProviderNeverFilledIn_AreReportedRatherThanSkipped()
    {
        // 2026-08-20 NY @ BOS. From the top of the 6th the feed began publishing play rows
        // with no narrative, no batter and no event, and had not filled them in by the
        // final: fourteen of them, thirteen the whole of New York's 6th and 7th. Denver
        // Bryant's 2.1 innings of relief are inside them, which is why the derivation has
        // no line for her at all against a boxscore line of 7 outs and 13 batters faced.
        // Not a mound-tracking failure: the rows announcing her name her correctly, and
        // every play she threw is blank.
        //
        // The fixture is this game as it stood at `02:07Z`, and it is asserted as a payload
        // rather than as a prediction: whether the provider goes back and fills the rows in
        // is open (caveat 41), and if it does, the game reconciles and this test still
        // passes on the bytes it holds. What the fix is for is the sentence a reader gets
        // meanwhile — without it the only trace is New York's team totals, and the cause
        // reads as this site having misread a play.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-dtksss0az7dpa97f-20260821T020750Z.json")));

        Assert.Equal(14, derived.Problems.Count(p => p.Contains(NoDescription)));
        Assert.Contains("Play seq 77 (top 6)", Assert.Single(derived.Problems, p => p.Contains("seq 77")));
        Assert.DoesNotContain(derived.Pitching, p => p.PlayerName == "Denver Bryant");
    }

    [Fact]
    public void TheClauseThatLostItsVerb_IsReportedAsTheProvidersAndNotGuessedAt()
    {
        // 2026-08-30 LA @ ?, `mksw641s8uwrx6vp` sequence 10: "Caitlin Eynon doubled down
        // the lf line, 2 RBI (0-2 KFF); Sarah Edwards advanced to third; Jamie Mackay
        // scored; Samaria Benitez Samaria Benitez." The last clause is a name printed
        // twice with the verb gone (caveat 46).
        //
        // Everything in the game reconciles if that clause is `Samaria Benitez scored` —
        // the play's own `2 RBI` against a single `scored` clause says as much, and the
        // four discrepancies it leaves are all runs: Benitez's, Emi Saiki's R and ER, and
        // the Queens' team total. Deriving it anyway would be reading a run out of an RBI
        // count, which is correcting the feed and not explaining it (ADR-0005), so the
        // numbers stay withheld and what changes is the sentence the reader gets: the
        // clause quoted and named as the provider's, rather than the team-total shape's
        // "a play somewhere in this game was read wrong".
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-mksw641s8uwrx6vp-20260830T222855Z.json")));

        var problem = Assert.Single(derived.Problems);
        Assert.Contains("Play seq 10 (bottom 1)", problem);
        Assert.Contains("'Samaria Benitez Samaria Benitez'", problem);

        // The run the clause held is simply not there: one derived against the box score's
        // two, and no correction put in its place.
        Assert.Equal(1, Batting(derived, "Samaria Benitez").Runs);

        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-mksw641s8uwrx6vp-20260830T222855Z.json")));
        Assert.False(report.IsClean);
        Assert.Contains("published corrupted", QuarantineCauses.Explain(
            "mksw641s8uwrx6vp", report.Discrepancies.Select(d => d.Description).ToList()));
    }

    [Fact]
    public void TheBatterWhoHadBeenSubstitutedOut_IsCreditedAsTheBoxScoreHasIt()
    {
        // 2026-08-22 SF @ BOS. Seq 78 is `Liz Gilder to p for Ela Day-Bédard.`, and from
        // there the feed goes on naming Ela: seq 106 reads `Ela Day-Bédard struck out
        // swinging`, and its `batter_name` says the same (caveat 47). The official line
        // splits them by the kind of strikeout — Ela's one is `kl`, at seq 49, looking —
        // so the at-bat and the strikeout are Gilder's.
        //
        // Derived from the narrative alone: Gilder 1 AB and 0 SO against a boxscore 2 and
        // 1, Ela 4 and 2 against 3 and 1. The box score decides the name and nothing else
        // (ADR-0010), so what moves is one at-bat and one strikeout, and the team's totals
        // never change.
        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-swof9w8fb4z5n6yz-20260822T205836Z.json")));

        var gilder = Batting(report.Derived, "Liz Gilder");
        Assert.Equal(2, gilder.AtBats);
        Assert.Equal(1, gilder.Strikeouts);
        var ela = Batting(report.Derived, "Ela Day-Bédard");
        Assert.Equal(3, ela.AtBats);
        Assert.Equal(1, ela.Strikeouts);

        Assert.True(report.IsClean);
        var disclosure = Assert.Single(report.Reattributions);
        Assert.Contains("1 AB, 1 SO", disclosure);
        Assert.Contains("Liz Gilder to p for Ela Day-Bédard.", disclosure);
    }

    [Fact]
    public void TheSubstituteWithNoDerivedLineAtAll_IsGivenOne()
    {
        // 2026-08-27 LA @ NY, the same defect where the player coming in has no line of her
        // own to correct: every trip Mo'ne Davis took is under Amira Hondras's name, so the
        // derivation produces no Davis at all. Seq 99's single, and the run it became at
        // seq 101, are hers — she entered at seq 52 (`Mo'ne Davis to cf for Amira
        // Hondras.`), which rules out the other single under Hondras's name in the 2nd.
        //
        // The batting order agrees at seq 99 and is not what decides it: the order says
        // spot 5 was also due at seq 74, where the box score keeps the strikeout on
        // Hondras. Following the order there would move a figure that is right today, which
        // is why the rule reads the official line and not the lineup (ADR-0010, caveat 47).
        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-zpp9h33tj77csmoq-20260828T015849Z.json")));

        var davis = Batting(report.Derived, "Mo'ne Davis");
        Assert.Equal(1, davis.AtBats);
        Assert.Equal(1, davis.Hits);
        Assert.Equal(1, davis.Runs);
        Assert.Equal(1, davis.PlateAppearances);

        var hondras = Batting(report.Derived, "Amira Hondras");
        Assert.Equal(4, hondras.AtBats);
        Assert.Equal(1, hondras.Hits);
        Assert.Equal(0, hondras.Runs);

        Assert.True(report.IsClean);
        Assert.Contains("1 AB, 1 R, 1 H", Assert.Single(report.Reattributions));
    }

    [Fact]
    public void AGameWhoseFiguresDoNotSwapCleanly_IsNotReattributed()
    {
        // The guard, stated on a game that is quarantined for something else: the corrupted
        // clause of caveat 46 leaves Samaria Benitez a run short with nobody holding it, so
        // there is no pair and no swap, and the box score decides nothing. Reattribution is
        // for one shape only — anything with a residue in it stays quarantined (ADR-0010).
        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-mksw641s8uwrx6vp-20260830T222855Z.json")));

        Assert.Empty(report.Reattributions);
        Assert.False(report.IsClean);
    }

    [Theory]
    [InlineData("boxscore-7sh6ncqvuaz87451-20260815T020439Z.json")]
    [InlineData("boxscore-7sh6ncqvuaz87451-20260821T144538Z.json")]
    public void ASacrificeBunt_IsReadFromTheFlagHoweverTheClauseEnds(string fixtureName)
    {
        // The same play in the same game, six days apart. `7sh6ncqvuaz87451` sequence 29 is
        // where caveat 34 was found — a sacrifice bunt typed `groundout` with the sacrifice
        // expressed only as a `SAC` flag — and on 2026-08-21 the provider reworded it from
        // `grounded out to p, SAC` to `grounded out to p, SAC, bunt`. The scoring did not
        // move; the wording did, and an `EndsWith(", SAC")` stopped seeing it, charging
        // Leguizamon an at-bat the official line exempts all over again.
        //
        // Both fixtures, because the point is that the flag is read the same either way.
        // Pinning only the newer one would leave the older wording free to break in the
        // next tidy-up of this branch, which is exactly how it broke this time.
        var derived = GameDerivation.Derive(ArchiveBoxscores.Load(FixturePath(fixtureName)));

        var leguizamon = Batting(derived, "Joely Leguizamon");
        Assert.Equal(1, leguizamon.SacrificeHits);
        Assert.Equal(3, leguizamon.AtBats);
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void AnInfieldFlyIsAnOutAndAnAtBat_AndADroppedFoulBallIsNeither()
    {
        // 2026-08-26 BOS @ LA. The game reconciled for nine days as
        // `Diana Ibarra popped up to ss` at seq 43, and on 2026-09-05 the provider
        // republished the whole play-by-play: seq 43 became
        // `Diana Ibarra infield fly to ss`, typed `unknown`, and a row that had never
        // existed — `Ashton Lansdell Dropped foul ball, E3` — was inserted as the new seq
        // 45, shifting every sequence after it by one (caveat 42, caveat 50).
        //
        // Both clauses in one test because they are the same revision and the same
        // half-inning, and because what each one is worth is only legible against the
        // other: the infield fly is an out and an at-bat, the dropped foul is neither, and
        // reading either one the way the other should be read leaves the bottom of the 3rd
        // wrong in the same direction.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-v4tqgh11vbo55wl3-20260905T010057Z.json")));

        // Exactly one out and exactly one at-bat for the infield fly, which is what pins
        // it between the two ways to get it wrong. Ibarra batted once and was hit by a
        // pitch once, so an at-bat charged twice or not at all shows up here rather than
        // in a total somebody has to reason backwards from.
        var ibarra = Batting(derived, "Diana Ibarra");
        Assert.Equal(1, ibarra.AtBats);
        Assert.Equal(2, ibarra.PlateAppearances);

        // Nothing whatsoever for the dropped foul: Lansdell's trip is the strikeout at the
        // next sequence, and the row in the middle of it must not become a plate
        // appearance of its own. Four trips (2 AB, a walk, a hit by pitch), one strikeout.
        var lansdell = Batting(derived, "Ashton Lansdell");
        Assert.Equal(2, lansdell.AtBats);
        Assert.Equal(4, lansdell.PlateAppearances);
        Assert.Equal(1, lansdell.Strikeouts);

        // The pitcher's side of both: 4.1 innings is 13 outs, and 26 batters faced counts
        // Ibarra's trip once and Lansdell's once. The out was the whole of what cascaded —
        // an out missing at seq 43 put the derivation one behind the feed's `outs` field
        // for the rest of the half-inning, which is why three plays that hold nothing
        // unusual reported a disagreement each.
        var schiano = Pitching(derived, "Gigi Schiano");
        Assert.Equal(13, schiano.Outs);
        Assert.Equal(26, schiano.BattersFaced);

        // No unrecognized clause and no `outs field says` — a second out charged at seq 43
        // would land here rather than anywhere above.
        Assert.Empty(derived.Problems);

        Assert.True(Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-v4tqgh11vbo55wl3-20260905T010057Z.json"))).IsClean);
    }

    [Fact]
    public void ABlankNarrativeThatStillNamesTheBatter_StaysSilentlySkipped()
    {
        // The narrower half of the rule above. `qik38y6p8336rqzc` sequence 44 is blank
        // too, but it names Caitlin Eynon at the plate: a row whose text failed, not a row
        // the provider never wrote. Three archived games carry one of these and all three
        // reconcile exactly, so reporting them would withhold correct lines to announce a
        // gap that costs nothing (caveat 41).
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-qik38y6p8336rqzc-20260810T132354Z.json")));

        Assert.Empty(derived.Problems);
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
            ArchiveBoxscores.Load(FixturePath("boxscore-qik38y6p8336rqzc-20260810T132354Z.json")));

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
            ArchiveBoxscores.Load(FixturePath("boxscore-qik38y6p8336rqzc-20260810T132354Z.json")));

        Assert.Equal(2, Batting(derived, "Maggie Foxx").Hits);
        Assert.Equal(3, Pitching(derived, "Rosi del Castillo").Outs);
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void BattersInterference_RetiresTheBatterAndChargesHerTheAtBat()
    {
        // 2026-08-22 NY @ LA, sequence 60: "Adelaide Frank out on batter's interference."
        // Typed `out`, like a batter thrown out on the bases, but naming no base — nobody
        // threw anywhere — so the `out at` discriminator did not recognize it and the
        // clause fell through to the baserunning branch and was reported unread.
        //
        // Everything the game was quarantined for is downstream of that one clause: the
        // out, Frank's at-bat, and Jaida Lee's batter faced, plus the outs field of the
        // very next play disagreeing once the half-inning was an out short.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-n89hf3ji823n4p07-20260823T225755Z.json")));

        Assert.Equal(3, Batting(derived, "Adelaide Frank").AtBats);
        Assert.Equal(0, Batting(derived, "Adelaide Frank").Hits);

        var lee = Pitching(derived, "Jaida Lee");
        Assert.Equal(11, lee.Outs);
        Assert.Equal(12, lee.BattersFaced);
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void CatchersInterference_PutsTheBatterOnWithoutAnAtBat()
    {
        // 2026-08-28 BOS @ SF, sequence 53: "Jua Park reached on catcher's interference."
        // The opposite call to the one above and the opposite line: she is awarded first,
        // it is neither an at-bat nor a walk, and the only batting counter it moves is the
        // plate appearance. It arrives typed `unknown`, in among the substitutions.
        //
        // The `Reached` is the half that shows: three plays later Park scores, and without
        // a pitcher on the hook for her the reader was told so in as many words — "no
        // pitcher is responsible for Jua Park's run".
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-aqe6d881m2xt0khm-20260829T021349Z.json")));

        var park = Batting(derived, "Jua Park");
        Assert.Equal(2, park.AtBats);
        Assert.Equal(1, park.Walks);
        Assert.Equal(2, park.Runs);

        var benach = Pitching(derived, "Paloma Benach");
        Assert.Equal(10, benach.BattersFaced);
        Assert.Equal(5, benach.Runs);
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void ADroppedThirdStrikeReachedAndThenThrownOut_StillCountsTheOut()
    {
        // Same game, sequence 95: "Suzuka Yamamoto struck out swinging, reached first on
        // an error by c, out at second p to ss." Three events in the batter's own clause.
        // The dropped-third-strike branch stopped at the middle one and put her on, so the
        // out she was then thrown out for went nowhere and Peyton Coria finished an out
        // short of her two innings — the same shape as a hit stretched into an out, and it
        // now uses the same guard.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-aqe6d881m2xt0khm-20260829T021349Z.json")));

        var yamamoto = Batting(derived, "Suzuka Yamamoto");
        Assert.Equal(1, yamamoto.AtBats);
        Assert.Equal(0, yamamoto.Hits);
        Assert.Equal(1, yamamoto.Strikeouts);

        var coria = Pitching(derived, "Peyton Coria");
        Assert.Equal(6, coria.Outs);
        Assert.Equal(3, coria.Strikeouts);
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void TheReliefStintNoPlayNames_IsAttributedFromTheAppearanceOrder()
    {
        // Same game, the defect that kept it quarantined for five days (#89). The feed's
        // `pitcher_name` is populated from substitution narratives, and the row announcing
        // Peyton Coria was published with an empty narrative — so the field froze on
        // Kelsie Whitmore and stamped all eleven of Coria's batters with her. The plays
        // are all there; only the name on them is wrong. Two rows say so: Whitmore moves
        // to centre field at sequence 41, which she cannot do and keep pitching, and
        // sequence 44 is the game's only blank narrative.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-qik38y6p8336rqzc-20260810T132354Z.json")));

        var coria = Pitching(derived, "Peyton Coria");
        Assert.Equal(6, coria.Outs);
        Assert.Equal(11, coria.BattersFaced);
        Assert.Equal(2, coria.Hits);
        Assert.Equal(2, coria.Runs);
        Assert.Equal(3, coria.Walks);

        var whitmore = Pitching(derived, "Kelsie Whitmore");
        Assert.Equal(9, whitmore.Outs);
        Assert.Equal(19, whitmore.BattersFaced);
        Assert.Equal(8, whitmore.Hits);
        Assert.Equal(7, whitmore.Runs);
        Assert.Equal(1, whitmore.Walks);
        Assert.Equal(2, whitmore.Strikeouts);

        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void TheGameTheUnnamedReliefStintQuarantined_NowReconciles()
    {
        // The whole point of the split above: it is a reconciliation, not an inference.
        // No other assignment of those two innings closes against the official lines.
        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-qik38y6p8336rqzc-20260810T132354Z.json")));

        Assert.True(report.IsClean,
            $"{string.Join("\n", report.Discrepancies)}");
    }

    [Fact]
    public void AMoundVacatedWithNoSuccessorLeft_QuarantinesRatherThanGuessing()
    {
        // The same payload with every relief line but the starter's removed, so the
        // appearance order runs out at exactly the point the plays vacate the mound.
        // Falling back has to be as loud as failing: with nobody to hand the innings to
        // the game is game-scoped-quarantined, not quietly left on the pitcher who is
        // provably in centre field.
        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-corrupted-vacated-mound-no-successor.json")));

        Assert.Contains(report.Discrepancies,
            d => d.IsGameScoped
                && d.Description.Contains("Kelsie Whitmore")
                && d.Description.Contains("left the mound"));
        Assert.Null(report.Publishable);
    }

    [Fact]
    public void AdvanceAndScoreInOneClause_CreditTheRunToTheRunnerWhoseNameOpensIt()
    {
        // 2026-08-08 (dmgjo870o24ty4q8): "Jaida Lee advanced to third, scored on an error
        // by lf, unearned." The advancement counterpart of the steal-then-scored shape —
        // matched before ScoredPattern so the run lands on Lee rather than on the phantom
        // "Jaida Lee advanced to third," (api-recon caveat 15).
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-dmgjo870o24ty4q8-20260808T214749Z.json")));

        Assert.Equal(1, Batting(derived, "Jaida Lee").Runs);
        Assert.DoesNotContain(derived.Batting, b => b.PlayerName.Contains("advanced to"));
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void PickoffWithoutThePickedOffPhrase_ChargesTheCaughtStealing()
    {
        // Same game: "Denver Bryant out at third c to 3b, caught stealing." The pickoff
        // clause fixed in a40f897 also occurs without the "picked off," in the middle, so
        // that phrase is optional; without it the clause falls through to RunnerOutPattern
        // and the CS is dropped (api-recon caveat 15).
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-dmgjo870o24ty4q8-20260808T214749Z.json")));

        Assert.Equal(1, Batting(derived, "Denver Bryant").CaughtStealing);
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void PickoffWithoutThePickedOffPhrase_AlsoChargesItInTheFollowingNightsGame()
    {
        // 2026-08-09 (8m8qyyfytlcngh7s): "Samaria Benitez out at second c to 2b, caught
        // stealing." The third game in three days to quarantine on this clause family.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-8m8qyyfytlcngh7s-20260809T020737Z.json")));

        Assert.Equal(1, Batting(derived, "Samaria Benitez").CaughtStealing);
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void TheExtraInningsRunnerPlacedOnSecond_IsCharged_ButNeverEarned()
    {
        // 2026-08-09 (uqnlzivjhyjg4cj9), the first archived game to go past seven. Each
        // extra half opens with "Elodie Ciamarro London Studer placed on second (0-0)" —
        // the batter due up in front of the runner the tiebreaker puts on (caveat 28).
        // The placement is no plate appearance and nobody's time on base; its whole stat
        // consequence is the run, charged to the pitcher who starts the inning and never
        // earned, which no word in the narrative says.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-uqnlzivjhyjg4cj9-20260810T132354Z.json")));

        var studer = Batting(derived, "London Studer");
        Assert.Equal(1, studer.Runs);
        Assert.Equal(4, studer.PlateAppearances); // Her four trips; the placement is not one.

        var blunt = Pitching(derived, "Kate Blunt");
        Assert.Equal(2, blunt.Runs);
        Assert.Equal(1, blunt.EarnedRuns);

        var osullivan = Pitching(derived, "Claire O'Sullivan");
        Assert.Equal(1, osullivan.Runs);
        Assert.Equal(0, osullivan.EarnedRuns);

        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void APlacedRunnersRun_IsNotChargedToThePitcherWhoFacedHerInningsEarlier()
    {
        // Same game, the half of the defect that was not a clause the parser could not
        // read: London Studer had reached against Paloma Benach in the 5th, and the entry
        // saying so was still in the responsible-pitcher table three innings later. With
        // the placement unread the run went to Benach — a wrong number that reconciled
        // as "derived 1, boxscore 0" against a pitcher who was no longer in the game.
        // Runners do not survive a half-inning, so neither does the table.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-uqnlzivjhyjg4cj9-20260810T132354Z.json")));

        var benach = Pitching(derived, "Paloma Benach");
        Assert.Equal(0, benach.Runs);
        Assert.Equal(0, benach.EarnedRuns);
    }

    [Fact]
    public void ARunnerThrownOutAfterAdvancing_IsStillOut()
    {
        // Same game: "Kate Blunt advanced to second, out at third rf to ss" is the
        // two-event clause family (caveat 15) in the one combination that had not turned
        // up — an advancement carrying an out rather than a run. The advancement branch
        // used to look only for ", scored", so both of this game's ran-into-an-out
        // clauses dropped their out, and every play after them read an out short.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-uqnlzivjhyjg4cj9-20260810T132354Z.json")));

        Assert.Equal(11, Pitching(derived, "Claire O'Sullivan").Outs);
        Assert.DoesNotContain(derived.Problems, p => p.Contains("outs field says"));
    }

    [Fact]
    public void ABatterRetiredAtFirst_KeepsHerAtBatAndTheBattersFacedAgainstHer()
    {
        // 2026-08-12 (rr37bu1ieptkbzhp): "Skylar Kaplan out at first 1b to p" — an
        // ordinary batting out spelled with the clause the action-phrase guard was built
        // to distrust (#101). The guard is right that no name spans "out at"; what it did
        // not say is who the clause belongs to, so the play arrived as a pure baserunning
        // entry and the batter lost her at-bat and the pitcher her batter faced.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-rr37bu1ieptkbzhp-20260813T111754Z.json")));

        Assert.Equal(2, Batting(derived, "Ashton Lansdell").AtBats);
        Assert.Equal(3, Batting(derived, "Skylar Kaplan").AtBats);
        Assert.Equal(18, Pitching(derived, "Liz Gilder").BattersFaced);
        Assert.Equal(8, Pitching(derived, "Meggie Meidlinger").BattersFaced);
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void AnOutPlayLedByARunnerClause_IsStillNobodysPlateAppearance()
    {
        // The false positive the discriminator has to refuse, and the only shape that can
        // produce one: an `out` play whose *leading* clause names somebody other than the
        // batter. Sequence 61 of 2026-08-02 (qk2oug9ikob2a1hl) is "Alexia Jorge out at
        // second rf to 2b." with `batter_name` Kelsie Whitmore — a pure baserunning entry
        // wearing the clause a batting out wears. Whitmore's five trips are elsewhere in
        // the game (sequences 2, 14, 30, 47 and 84); this row is none of them, and reading
        // it as one would charge her a sixth and the pitcher a batter she never faced.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json")));

        var whitmore = Batting(derived, "Kelsie Whitmore");
        Assert.Equal(5, whitmore.PlateAppearances);
        Assert.Equal(3, whitmore.AtBats); // The sacrifice fly and the walk are not at-bats.
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void ARunnerRetiredOnTheBases_StillGetsNoAtBatFromThatClause()
    {
        // The trailing half of the same distinction, in the game the batting outs came
        // from: "Andreanne Leblanc reached on a fielder's choice; Jill Albayati out at
        // third p to ss to 3b." Albayati is a runner — her "out at" clause trails a
        // clause of the batter's, and it must add nothing to her own line.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-rr37bu1ieptkbzhp-20260813T111754Z.json")));

        // Her four trips to the plate; the clause that retires her on the bases is not one.
        Assert.Equal(4, Batting(derived, "Jill Albayati").AtBats);
    }

    [Fact]
    public void ARunScoredOnAPassedBall_IsReadLikeTheWildPitchItIsTheTwinOf()
    {
        // 2026-08-13 (oxmfgfm084vlisfi): "Ticara Geldenhuis advanced to third; Denver
        // Bryant scored on a passed ball, unearned." The first `passed_ball` the feed has
        // ever sent — 45 rows across the whole archive, all of them in this one game —
        // and the event type was missing from the pure-baserunning case group that has
        // always held its twin `wild_pitch`. So the play fell through to the default and
        // was never processed at all: the run went uncounted, and one unread play left
        // five discrepancies behind it and quarantined all 25 lines in the game.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-oxmfgfm084vlisfi-20260814T024123Z.json")));

        Assert.Equal(1, Batting(derived, "Denver Bryant").Runs);

        // The run is charged to the pitcher on the mound, and the clause says unearned —
        // so it lifts her runs to the official 4 without touching her earned runs.
        var kim = Pitching(derived, "Rakyung Kim");
        Assert.Equal(4, kim.Runs);
        Assert.Equal(2, kim.EarnedRuns);

        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void TheGameThePassedBallQuarantined_NowReconciles()
    {
        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-oxmfgfm084vlisfi-20260814T024123Z.json")));

        Assert.True(report.IsClean, string.Join("\n", report.Discrepancies));
    }

    [Fact]
    public void ASacrificeBuntScoredAsAGroundout_ExemptsTheAtBat()
    {
        // 2026-08-14 (7sh6ncqvuaz87451): "Joely Leguizamon grounded out to p, SAC (0-0);
        // Skylar Kaplan advanced to third." The first sacrifice bunt the feed has ever
        // sent — and it arrived as event_type "groundout" with a ", SAC" flag in the
        // narrative, not as the "sacrifice" event type, which every prior sacrifice (all
        // of them flies) used. Read as a plain groundout it counted an at-bat the
        // official line exempts, and the two-figure disagreement (AB 4v3, SH 0v1)
        // withheld her line (api-recon caveat 34).
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-7sh6ncqvuaz87451-20260815T020439Z.json")));

        var leguizamon = Batting(derived, "Joely Leguizamon");
        Assert.Equal(3, leguizamon.AtBats);
        Assert.Equal(1, leguizamon.SacrificeHits);
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void TheGameTheSacrificeBuntQuarantined_NowReconciles()
    {
        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-7sh6ncqvuaz87451-20260815T020439Z.json")));

        Assert.True(report.IsClean, string.Join("\n", report.Discrepancies));
    }

    [Fact]
    public void AStealOfHome_ScoresARunTheProvidersRunsScoredNeverCounts()
    {
        // 2026-08-15 (20f8lv4g5kfttfg1), play 32, bottom 3: "Lexi Hastings stole second;
        // Beth Greenwood stole home." The season's first steal of home, and the second
        // member of caveat 14's family: `runs_scored` counts the narrative's `scored`
        // clauses literally, so this play carries 0 while the same payload gives Boston a
        // run in the 3rd and Greenwood `r: 1`. Counted against `runs_scored` the run read
        // as a miscount and withheld all 29 lines in a game whose every figure was right.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-20f8lv4g5kfttfg1-20260816T021756Z.json")));

        var greenwood = Batting(derived, "Beth Greenwood");
        Assert.Equal(1, greenwood.Runs);
        Assert.Equal(1, greenwood.StolenBases);
        Assert.Equal(0, greenwood.RunsBattedIn); // Nobody bats her in; she takes the plate.

        var hastings = Batting(derived, "Lexi Hastings");
        Assert.Equal(1, hastings.StolenBases);
        Assert.Equal(0, hastings.Runs);

        // The run is charged to the pitcher she reached against, and no clause says
        // unearned — Roche's official line is 3 R, 3 ER.
        var roche = Pitching(derived, "Michelle Roche");
        Assert.Equal(3, roche.Runs);
        Assert.Equal(3, roche.EarnedRuns);

        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void TheGameTheStealOfHomeQuarantined_NowReconciles()
    {
        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-20f8lv4g5kfttfg1-20260816T021756Z.json")));

        Assert.True(report.IsClean, string.Join("\n", report.Discrepancies));
    }

    /// <summary>
    /// The one hand-touched fixture in this file, and it says so in its name. It is the last
    /// archived snapshot of `ppkwakaltuvio20t` with a single narrative put back to the
    /// version the site ingested and still renders — the text quoted in #147. The provider
    /// settled eight of that game's plays after it went final (caveat 30), this among them,
    /// so the Archive's own last word reads `Raine Padgham out at third lf to 3b to c` and
    /// reconciles even against the parser that quarantined the game. Every other byte is the
    /// provider's, and the swap moves no figure: both tellings derive the same hit, the same
    /// out and the same run. Kept in the archive-wide sweep rather than behind the
    /// `corrupted-` prefix because nothing here is corrupt — the clause is a real provider
    /// clause, and it is the only copy of it anybody has.
    /// </summary>
    private const string TheGameAsTheSiteReadIt = "boxscore-ppkwakaltuvio20t-as-the-site-read-it.json";

    [Fact]
    public void AFieldingCreditEndingAtThePitcher_IsNotAPitchingChange()
    {
        // 2026-08-16 (ppkwakaltuvio20t): "Suzuka Yamamoto singled to shortstop, advanced to
        // second, RBI (1-0 B); Maïka Dumais advanced to third; Raine Padgham advanced to
        // third, out at home c to p; Ticara Geldenhuis scored." The third clause is the
        // advanced-then-out shape of `uqnlzivjhyjg4cj9` with the throw going catcher to
        // pitcher, so it ends `to p` — character for character the tail of caveat 1's
        // roster-move form. The substitution matcher took the whole clause in front of it
        // for an incoming pitcher's name and announced a pitching change for a woman called
        // "Raine Padgham advanced to third, out at home c", quarantining all 25 lines in the
        // game (#147, api-recon caveat 15).
        var derived = GameDerivation.Derive(ArchiveBoxscores.Load(FixturePath(TheGameAsTheSiteReadIt)));

        Assert.DoesNotContain(derived.Pitching, p => p.PlayerName.Contains("out at"));
        Assert.Empty(derived.Problems);

        // The real pitching changes in the same half-inning still land: the matcher is doing
        // necessary work and closing it off must not cost a genuine move. London Studer
        // relieves Gigi Schiano in the top of the 5th, one play before the clause above.
        Assert.Contains(derived.Pitching, p => p.PlayerName == "London Studer");
        Assert.Contains(derived.Pitching, p => p.PlayerName == "Gigi Schiano");
    }

    [Fact]
    public void APhantomPitcher_IsReportedWithTheClauseItWasReadFrom()
    {
        // What a quarantine reason has to carry to be actionable by itself (#148 §3). The
        // name in it is one this parser invented, so on its own it says only that something
        // went wrong; the clause it was cut out of says *what*, because the two differ by
        // the handful of characters the reading got wrong. #147 was only closable because
        // that difference happened to be visible — an investigation with no way to search
        // the Archive (deploy/MONITORING.md) has the reason string and nothing else.
        //
        // The fixture with one roster move's name replaced by a woman on neither roster,
        // which is what a phantom read out of a clause looks like from here. Done to the
        // JSON rather than as a checked-in fixture of its own: the only thing under test is
        // what the parser says when it refuses a name at the mound.
        var json = File.ReadAllText(FixturePath(TheGameAsTheSiteReadIt))
            .Replace("Alyssa Zettlemoyer to p for", "Wilhelmina Nobody to p for", StringComparison.Ordinal);

        var derived = GameDerivation.Derive(BoxscorePayload.Parse(json));

        var problem = Assert.Single(derived.Problems, p => p.Contains("is on neither roster"));
        Assert.Contains("'Wilhelmina Nobody'", problem);
        Assert.Contains("Wilhelmina Nobody to p for Jacqui Reynolds.", problem);
    }

    [Fact]
    public void TheGameTheFieldingCreditToThePitcherQuarantined_NowReconciles()
    {
        var report = Reconciliation.Reconcile(ArchiveBoxscores.Load(FixturePath(TheGameAsTheSiteReadIt)));

        Assert.True(report.IsClean, string.Join("\n", report.Discrepancies));
    }

    /// <summary>
    /// A committed fixture rather than a lean on the archive-wide theory, for the reason
    /// every other quarantine regression here is one: the archive is absent on a hosted
    /// runner, so a game only in the archive is proved on this machine and nowhere else —
    /// and the clause is a single-sighting shape (four snapshots, all of them this one play
    /// in this one game), which is exactly the kind the sweep cannot rediscover if it
    /// regresses. The fixture is the newest snapshot copied byte for byte, so the theory
    /// picks it up too and the two agree by construction.
    /// </summary>
    private const string TheSacrificeBuntThrownAway = "boxscore-oozmyb0viot6et3k-20260905T021508Z.json";

    [Fact]
    public void ASacrificeBuntTheFielderThrewAway_StillExemptsTheAtBat()
    {
        // 2026-09-04 (oozmyb0viot6et3k) sequence 36: "Suzu Narasaki reached first on an
        // error by 3b, SAC (1-0 B); Madison Willan advanced to second." Caveat 34's second
        // shape — the `SAC` flag on a clause that puts the batter on rather than one that
        // retires her. She gave herself up, the third baseman threw it away, and official
        // scoring credits the sacrifice and charges no at-bat all the same; read as a plain
        // reach-on-error it charged the at-bat and dropped the sacrifice hit (AB 2v1, SH
        // 0v1) and withheld her line.
        //
        // Her official line carries `sf: 1` as well, off a sacrifice fly typed
        // `event_type: "sacrifice"` elsewhere in the game. Asserted here because it is the
        // distinction the branch's credit rests on: the flag means a bunt, the event type
        // means a fly, and nothing may start reading a flagged reach as a fly.
        var derived = GameDerivation.Derive(ArchiveBoxscores.Load(FixturePath(TheSacrificeBuntThrownAway)));

        var narasaki = Batting(derived, "Suzu Narasaki");
        Assert.Equal(1, narasaki.AtBats);
        Assert.Equal(1, narasaki.SacrificeHits);
        Assert.Equal(1, narasaki.SacrificeFlies);
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void ABatterWhoReachedOnADroppedFly_IsChargedThePlateAppearanceAndTheAtBat()
    {
        // 2026-08-21 SF @ LA (awbrugq1q63c3uph), seq 8: "Ashton Lansdell reached first on a
        // dropped fly by cf, advanced to second on the error (0-1 K)." A fielding misplay
        // put her on, and the feed spelled it without the word `error` in the reaching
        // clause — the one such phrasing in the whole Archive, against 2,400-odd that say
        // `error` outright — so the pattern that reads a batter onto the bases missed it
        // (caveat 49).
        //
        // The two figures it cost are the two the game was quarantined for: Lansdell's
        // second at-bat and Whitmore's twenty-fifth batter faced. Nothing else moves —
        // the advancement to second is no stat and there is no runner clause behind it.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-awbrugq1q63c3uph-20260903T011806Z.json")));

        var lansdell = Batting(derived, "Ashton Lansdell");
        Assert.Equal(2, lansdell.AtBats);
        Assert.Equal(4, lansdell.PlateAppearances); // Two at-bats and two walks.
        Assert.Equal(1, lansdell.Hits); // Her home run, and not this — a misplay is no hit.

        Assert.Equal(25, Pitching(derived, "Kelsie Whitmore").BattersFaced);
        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void TheGameTheSacrificeBuntThrownAwayQuarantined_NowReconciles()
    {
        var report = Reconciliation.Reconcile(ArchiveBoxscores.Load(FixturePath(TheSacrificeBuntThrownAway)));

        Assert.True(report.IsClean, string.Join("\n", report.Discrepancies));
    }

    [Fact]
    public void TheGameTheDroppedFlyQuarantined_NowReconciles()
    {
        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-awbrugq1q63c3uph-20260903T011806Z.json")));

        Assert.True(report.IsClean, string.Join("\n", report.Discrepancies));
    }

    [Fact]
    public void AClauseNoBatterBranchClaims_IsAttributedRatherThanSwallowedSilently()
    {
        // The half of the defect above that mattered more than the phrasing. With no
        // branch claiming the clause, the play fell through to the runner machinery and
        // `AdvancedRunnerPattern` matched it — reading "Ashton Lansdell reached first on a
        // dropped fly by cf," as a runner's name — and an advancement carrying no trailing
        // event records nothing, so the parser reported nothing either. The game showed at
        // `/quarantine` as "the cause has not been established", which was true and was
        // the bug: the clause was right there in the play the two short figures came from.
        //
        // Asserted on the payload with the widened pattern's own words taken out, which is
        // the state the parser was in before this commit and the state the next novel
        // phrasing will arrive in. Whatever no batter branch claims is now named, with the
        // narrative it was cut out of quoted (#148 §3), and in the wording the release gate
        // blocks on — this is this site misreading a play, not the league publishing a bad
        // one.
        var json = File.ReadAllText(FixturePath("boxscore-awbrugq1q63c3uph-20260903T011806Z.json"))
            .Replace("reached first on a dropped fly by cf", "put in play to cf", StringComparison.Ordinal);

        var derived = GameDerivation.Derive(BoxscorePayload.Parse(json));

        var problem = Assert.Single(derived.Problems);
        Assert.Contains("Play seq 8 (bottom 1)", problem);
        Assert.Contains("is on neither roster", problem);
        Assert.Contains("Ashton Lansdell put in play to cf,", problem);
        Assert.Equal(Attribution.ThisSite, QuarantineCauses.AttributionOfShape(problem));
    }

    [Fact]
    public void ARunnerAdvancingUnderHerOwnName_IsStillNotAProblem()
    {
        // The guard's false-positive case, and the reason it asks the roster rather than
        // the clause: "Amanda Gianelloni advanced to second on a wild pitch." records
        // nothing too, and must go on recording nothing quietly. Nothing in the Archive
        // trips the guard — every snapshot of every game, not just the newest of each —
        // and this game holds five of the shape, three of them behind a runner who is not
        // the batter.
        var derived = GameDerivation.Derive(
            ArchiveBoxscores.Load(FixturePath("boxscore-gstfxmwv1zkcza31-20260904T030055Z.json")));

        Assert.Empty(derived.Problems);
    }

    [Fact]
    public void ADroppedThirdStrikeOnAWildPitch_IsStillReadByTheStrikeoutBranchAlone()
    {
        // 2026-08-30 (gstfxmwv1zkcza31) seq 2: "Denae Benites struck out swinging, reached
        // first on a wild pitch (2-2 BBFSS)." The other clause in the Archive that says
        // `reached first on a …` and is not a fielding misplay — and it is typed
        // `strikeout`, so the switch claims it on the event type long before the widened
        // misplay pattern is consulted (caveat 44). Pinned because widening that pattern is
        // exactly the change that could have started reading this one as an ordinary
        // reaching: it would still charge the at-bat, and would silently drop the strikeout
        // off both her line and the pitcher's.
        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-gstfxmwv1zkcza31-20260904T030055Z.json")));

        var benites = Batting(report.Derived, "Denae Benites");
        Assert.Equal(4, benites.AtBats);
        Assert.Equal(1, benites.Strikeouts);
        Assert.Equal(1, benites.Hits);

        Assert.True(report.IsClean, string.Join("\n", report.Discrepancies));
    }

    [Theory]
    [MemberData(nameof(FinalSnapshots))]
    public void NoDerivedLineEverCarriesAnActionPhraseInItsName(string path)
    {
        // The property the three instance patches were each re-establishing by hand: a
        // player name never contains an action phrase, so a derived line that carries one
        // is a lazy name group having swallowed the clause in front of it (#79). This is
        // the invariant the shared Name group encodes, asserted end to end.
        var derived = GameDerivation.Derive(ArchiveBoxscores.Load(path));

        var names = derived.Batting.Select(b => b.PlayerName)
            .Concat(derived.Pitching.Select(p => p.PlayerName));

        foreach (var name in names)
            foreach (var verb in GameDerivation.ActionPhrases)
                Assert.False(name.Contains(verb, StringComparison.Ordinal),
                    $"{Path.GetFileName(path)}: derived line '{name}' contains the action phrase '{verb}'");
    }

    [Theory]
    [MemberData(nameof(FinalSnapshots))]
    public void NoPlayerAnnouncedIntoAPosition_EverCarriesAnActionPhraseInHerName(string path)
    {
        // The half of the property above that #79 did not reach, and the hole #147 fell
        // through. A woman announced into a position is named long before she has a stat to
        // her name — and if she is a phantom she never gets one, because the roster refuses
        // her at the mound — so no assertion about *derived lines* can see her. Asked of the
        // parser's own reading of each play instead, which is where the name is decided.
        var payload = ArchiveBoxscores.Load(path);

        foreach (var play in payload.Plays)
            if (GameDerivation.RosterMove(play) is { } move)
                foreach (var verb in GameDerivation.ActionPhrases)
                    Assert.False(move.Name.Contains(verb, StringComparison.Ordinal),
                        $"{Path.GetFileName(path)}: play {play.Sequence} announces "
                        + $"'{move.Name}' to {move.Position}, and that name contains the "
                        + $"action phrase '{verb}'");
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
        Assert.Contains(report.Discrepancies,
            d => d.Description.Contains("Peyton Coria") && d.Description.Contains("no id"));
    }

    [Fact]
    public void AGameScopedDiscrepancy_WithholdsEveryLineInTheGame()
    {
        // The safety property the per-player split rests on (#80). An id-less stat line
        // names nobody we can key on, so there is no line to single out and no way to
        // know whose numbers it should have moved: the whole game stays unpublished,
        // exactly as it did before player-scoped withholding existed.
        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-corrupted-coria-missing-id.json")));

        Assert.Contains(report.Discrepancies, d => d.IsGameScoped);
        Assert.Null(report.Publishable);
    }

    [Fact]
    public void CorruptedBoxscore_ReportsTheSpecificDiscrepancy()
    {
        // A real payload with one official stat tampered: Gianelloni's hits 3 → 4.
        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-corrupted-gianelloni-hits.json")));

        Assert.False(report.IsClean);
        var discrepancy = Assert.Single(report.Discrepancies).Description;
        Assert.Contains("Amanda Gianelloni", discrepancy);
        Assert.Contains("H", discrepancy);
        Assert.Contains("3", discrepancy);
        Assert.Contains("4", discrepancy);
    }

    [Fact]
    public void ADiscrepancyThatNamesAPlayer_WithholdsOnlyHerLineInThatFamily()
    {
        // Same tampered payload, read as #80 reads it: the one disagreement names
        // Gianelloni and it is about her batting, so her batting line is the only thing
        // the game may not publish. Everyone else's batting, every pitching line, and
        // her own pitching had she thrown a pitch are all still proven.
        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-corrupted-gianelloni-hits.json")));

        var publishable = Assert.IsType<DerivedGame>(report.Publishable);
        Assert.DoesNotContain(publishable.Batting, b => b.PlayerName == "Amanda Gianelloni");
        Assert.Equal(report.Derived.Batting.Count - 1, publishable.Batting.Count);
        Assert.Equal(report.Derived.Pitching.Count, publishable.Pitching.Count);
    }

    [Fact]
    public void ACleanGame_PublishesEveryLineItDerived()
    {
        // The unremarkable case, asserted because the filter above sits on the same
        // path: nothing about publishing per player may cost a proven game a line.
        var report = Reconciliation.Reconcile(
            ArchiveBoxscores.Load(FixturePath("boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json")));

        Assert.True(report.IsClean);
        Assert.Same(report.Derived, report.Publishable);
    }

    private static string FixturePath(string fileName) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", fileName);

    private static DerivedBattingStats Batting(DerivedGame derived, string playerName) =>
        Assert.Single(derived.Batting, b => b.PlayerName == playerName);

    private static DerivedPitchingStats Pitching(DerivedGame derived, string playerName) =>
        Assert.Single(derived.Pitching, p => p.PlayerName == playerName);
}
