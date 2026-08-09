using WpblStats.Core.Domain;

namespace WpblStats.Tests;

/// <summary>
/// The seam-2 qualification suite: the threshold arithmetic alone, no database and no
/// page. What is pinned here is the rule (#82), not how many players are either side of
/// it — those counts move with every game, so a test written against them would record
/// one afternoon rather than a decision.
/// </summary>
public sealed class QualificationTests
{
    [Fact]
    public void AGameTheSiteWithheld_ComesOffHerDenominator()
    {
        Assert.Equal(3, Qualification.GamesMeasuredAgainst(teamGames: 4, withheldGames: 1));
    }

    [Fact]
    public void AGameSheSatOut_StillCountsAgainstHer()
    {
        // The subtraction is never told how many games she played, and that is the whole
        // of the distinction: the threshold measures opportunity, and a bench player had
        // it. Only a game the site could not prove is ours to take back.
        Assert.Equal(4, Qualification.GamesMeasuredAgainst(teamGames: 4, withheldGames: 0));
    }

    [Fact]
    public void AWithheldGame_LowersHerBarByExactlyThatGame()
    {
        // Four team games is 12.4 PA, three is 9.3. A hitter with the 10 plate appearances
        // the site could prove is short of the first bar and past the second — she is on
        // the board because the game we could not prove is no longer counted against her.
        Assert.False(Qualification.BatterQualifies(10, Qualification.GamesMeasuredAgainst(4, 0)));
        Assert.True(Qualification.BatterQualifies(10, Qualification.GamesMeasuredAgainst(4, 1)));

        // Pitching is the same subtraction over its own family's withheld games: 11 outs
        // is short of four innings and past three.
        Assert.False(Qualification.PitcherQualifies(11, Qualification.GamesMeasuredAgainst(4, 0)));
        Assert.True(Qualification.PitcherQualifies(11, Qualification.GamesMeasuredAgainst(4, 1)));
    }

    [Fact]
    public void EveryGameWithheld_LeavesNoBarAtAll()
    {
        // Her team's whole schedule withheld leaves nothing to measure her against, which
        // is the honest answer: we have suppressed the whole of her opportunity.
        Assert.Equal(0, Qualification.GamesMeasuredAgainst(teamGames: 3, withheldGames: 3));
        Assert.True(Qualification.BatterQualifies(1, 0));

        // But a bar of zero is not a way onto the board with nothing on your line. A pinch
        // runner has a season batting line and no plate appearance, and there is no rate
        // to rank her by.
        Assert.False(Qualification.BatterQualifies(0, 0));
        Assert.False(Qualification.PitcherQualifies(0, 0));
    }
}
