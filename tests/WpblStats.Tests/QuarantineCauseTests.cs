using WpblStats.Core.Curation;

namespace WpblStats.Tests;

/// <summary>
/// What <c>/quarantine</c> tells a reader went wrong, at the seam where it is decided:
/// discrepancy strings in, one sentence of cause out, no database and no page (#81).
///
/// The thing worth pinning here is the boundary between the two layers. Classification is
/// the floor and it is genuinely blind to the most important case — a bare comparison
/// carries no cause — so a game whose cause is known has to come from the curated map or
/// the page prints "we have not established why" about the one game we have.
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
    public void TheGameWhoseCauseIsKnown_ExplainsItInsteadOfSayingItCannotBeClassified()
    {
        // The acceptance case. Its discrepancies are all bare comparisons of Coria's and
        // Whitmore's pitching — the shape classification cannot read — and it is the one
        // game whose cause is documented in full (api-recon caveat 24).
        //
        // Written out rather than derived from the archived payload of that game: the
        // snapshot this repo holds is from before the provider repaired Coria's empty id,
        // and it reconciles clean here. The 12-discrepancy state is production's, and
        // reproducing it would mean checking in a doctored payload to prove a mapping.
        string[] reasons =
        [
            "Peyton Coria (vjeeaoxap16nadnw) pitching outs — derived 0, boxscore 6",
            "Peyton Coria (vjeeaoxap16nadnw) pitching BF — derived 0, boxscore 11",
            "Kelsie Whitmore (5htcb87cbshse09e) pitching outs — derived 15, boxscore 9",
        ];

        // Same strings, no curated note: the floor is honest about knowing nothing.
        Assert.Contains("has not been established", QuarantineCauses.Explain("unknown-game", reasons));

        var cause = QuarantineCauses.Explain("qik38y6p8336rqzc", reasons);
        Assert.Contains("Peyton Coria", cause);
        Assert.Contains("appear in no play", cause);
        Assert.DoesNotContain("has not been established", cause);
    }
}
