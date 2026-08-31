using WpblStats.Core.Domain;

namespace WpblStats.Tests;

/// <summary>
/// The seam-2 qualification suite: the threshold arithmetic alone, no database and no
/// page. What is pinned here is the rule (#82), not how many players are either side of
/// it — those counts move with every game, so a test written against them would record
/// one afternoon rather than a decision.
///
/// <para>
/// The rule had a second half until #171: a game the site could not prove came off the
/// player's denominator, because withholding her line had taken her numerator away with
/// it. ADR-0011 publishes the league's figures for such a line, so no numerator is short
/// and there is one bar per team again. What is left to pin is that the bar is the team's
/// completed games and that a bar of zero is not a way onto a board.
/// </para>
/// </summary>
public sealed class QualificationTests
{
    [Fact]
    public void ABarOfOneTeamGame_IsThreePointOnePlateAppearances()
    {
        // 3.1 PA per team game, so four games asks 12.4 and three asks 9.3: a hitter with
        // ten is on the board at three and off it at four.
        Assert.False(Qualification.BatterQualifies(10, 4));
        Assert.True(Qualification.BatterQualifies(10, 3));
    }

    [Fact]
    public void ThePitchingBar_IsOneInningPerTeamGame()
    {
        // Eleven outs is three and two thirds: short of four innings, past three.
        Assert.False(Qualification.PitcherQualifies(11, 4));
        Assert.True(Qualification.PitcherQualifies(11, 3));
    }

    [Fact]
    public void AGameSheSatOut_StillCountsAgainstHer()
    {
        // The threshold is never told how many games she played, and that is the whole of
        // the distinction: it measures opportunity, and a bench player had it. Nothing is
        // taken back on her behalf — since ADR-0011 every game her team completed is a
        // game her line is published for, proved or the league's.
        Assert.False(Qualification.BatterQualifies(3, 4));
    }

    [Fact]
    public void NoTeamGameYet_IsABarOfZero_AndStillNotAWayOntoABoard()
    {
        // Opening night, before anything is final: everybody's denominator is zero.
        Assert.True(Qualification.BatterQualifies(1, 0));

        // But a bar of zero is not a way onto the board with nothing on your line. A pinch
        // runner has a season batting line and no plate appearance, and there is no rate
        // to rank her by.
        Assert.False(Qualification.BatterQualifies(0, 0));
        Assert.False(Qualification.PitcherQualifies(0, 0));
    }
}
