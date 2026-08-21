using WpblStats.Core.Curation;

namespace WpblStats.Tests;

/// <summary>
/// What <c>/quarantine</c> tells a reader went wrong, at the seam where it is decided:
/// discrepancy strings in, one sentence of cause out, no database and no page (#81).
///
/// The thing worth pinning here is the boundary between the two layers. Classification is
/// the floor and it is genuinely blind to the case that matters most — a bare comparison
/// carries no cause — so a game whose cause somebody has worked out has to come from the
/// curated map or the page says nothing was established about it. The map is empty as of
/// #89 (see the last test), which changes what the layer holds and not what it is for.
/// </summary>
public sealed class QuarantineCauseTests
{
    [Fact]
    public void AMisreadClause_IsNamedAsThisSitesDefectRatherThanTheFeeds()
    {
        var cause = QuarantineCauses.Explain("some-game", [
            "Play-by-play name 'Jaida Lee advanced to third,' matches no rostered player",
            "Kelsie Whitmore (vjee) batting R — derived 1, boxscore 0",
        ]);

        Assert.Contains("this site's reading", cause);
        Assert.DoesNotContain("has not been established", cause);
    }

    [Fact]
    public void AMisreadClauseAnnouncedAsAPitchingChange_IsNamedTheSameWay()
    {
        // The second reason string for "the name we derived is on no roster", and the one
        // that fell through to "the cause has not been established" while `ppkwakaltuvio20t`
        // was quarantined (#147). A phantom read out of a substitution clause never reaches
        // the roster resolver — it is refused at the mound — so it announces itself in this
        // wording instead, and a classifier that knows only the other wording tells a reader
        // nothing is known about a discrepancy whose own text says we misread a play.
        // Quoted in the shape the reason string has carried since #148 §3 — the invented
        // name *and* the clause it was read from — because the classifier matches on these
        // strings and the fragment it keys on has to survive the evidence being added.
        var cause = QuarantineCauses.Explain("some-game", [
            "Play seq 71 (top 5): 'Raine Padgham advanced to third, out at home c' was announced "
                + "as pitcher but is on neither roster — read from the play description "
                + "'Raine Padgham advanced to third, out at home c to p'",
        ]);

        Assert.Contains("this site's reading", cause);
        Assert.DoesNotContain("has not been established", cause);
    }

    [Fact]
    public void AStatLineWithNoId_IsNamedAsTheFeedsDefect()
    {
        var cause = QuarantineCauses.Explain(
            "some-game", ["Boxscore player 'Peyton Coria' carries a stat line but no id"]);

        Assert.Contains("the feed", cause);
    }

    [Fact]
    public void ABareComparison_SaysTheCauseIsNotKnownRatherThanInventingOne()
    {
        // The honest floor, and the reason the curated layer exists at all: nothing in
        // this string says which side is wrong or why.
        var cause = QuarantineCauses.Explain(
            "some-game", ["Kelsie Whitmore (vjee) pitching outs — derived 9, boxscore 6"]);

        Assert.Contains("has not been established", cause);
    }

    [Fact]
    public void AnEmptyPlay_OutranksTheTeamTotalsItLeavesShort()
    {
        // Both shapes are present in `dtksss0az7dpa97f` and the order decides which one a
        // reader is handed. "Team totals" would tell them a play was read wrong and not
        // which — true of a parser defect, and wrong here: the play was never written
        // down. The two differ in what the reader should do about it, which is why the
        // specific one has to win.
        var cause = QuarantineCauses.Explain("dtksss0az7dpa97f", [
            "Play seq 77 (top 6): the provider published this play with no description and no batter",
            "New York Heights team totals R — derived 8, boxscore 9",
        ]);

        Assert.Contains("gap is in the feed", cause);
        Assert.DoesNotContain("read wrong", cause);
    }

    [Fact]
    public void TheGameThatHeldTheOnlyCuratedNote_NoLongerHasOne()
    {
        // The note that used to stand here said Peyton Coria's two innings of relief
        // appeared in no play of `qik38y6p8336rqzc`. They did appear — under Kelsie
        // Whitmore's name, because the substitution row announcing Coria was published
        // with an empty narrative (#89) — and the game reconciles now. ADR-0005 has a
        // note self-expire when that happens rather than get reworded, so the curated
        // layer is empty and every game falls through to classification.
        var cause = QuarantineCauses.Explain(
            "qik38y6p8336rqzc", ["Peyton Coria (vjeeaoxap16nadnw) pitching outs — derived 0, boxscore 6"]);

        Assert.DoesNotContain("appear in no play", cause);
        Assert.Contains("has not been established", cause);
    }
}
