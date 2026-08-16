namespace WpblStats.Web;

/// <summary>
/// The one place a stat abbreviation is spelled out. Legends render from this, so a
/// column header without an entry fails loudly at render time instead of shipping an
/// unexplained abbreviation.
/// </summary>
public static class StatGlossary
{
    private static readonly Dictionary<string, string> Terms = new()
    {
        ["G"] = "Games",
        ["PA"] = "Plate appearances",
        ["AB"] = "At bats",
        ["R"] = "Runs scored",
        ["H"] = "Hits",
        ["E"] = "Errors",
        ["2B"] = "Doubles",
        ["3B"] = "Triples",
        ["HR"] = "Home runs",
        ["RBI"] = "Runs batted in",
        ["BB"] = "Walks (bases on balls)",
        ["HBP"] = "Hit by pitch",
        ["SO"] = "Strikeouts",
        ["SB"] = "Stolen bases",
        ["CS"] = "Caught stealing",
        ["SF"] = "Sacrifice flies",
        ["SH"] = "Sacrifice hits (bunts)",
        ["GIDP"] = "Grounded into double plays",
        ["AVG"] = "Batting average",
        ["OBP"] = "On-base percentage",
        ["SLG"] = "Slugging percentage",
        ["OPS"] = "On-base plus slugging",
        ["IP"] = "Innings pitched",
        ["ER"] = "Earned runs",
        ["ERA"] = "Earned run average, per nine innings",
        ["WHIP"] = "Walks plus hits per inning pitched",
        ["K/BB"] = "Strikeout-to-walk ratio",
        ["Pos"] = "Fielding position; on a season line, every position played, most games first",
        ["TC"] = "Total chances (putouts plus assists plus errors)",
        ["PO"] = "Putouts",
        ["A"] = "Assists",
        ["DP"] = "Double plays she took part in",
        ["FLD%"] = "Fielding percentage — putouts plus assists, over total chances",
        // Deliberately not "SB"/"CS": those are the batting pair, and on a player page
        // both legends are read side by side. The provider charges each of these to the
        // catcher and the pitcher alike, so neither is a statement about the catcher.
        ["SBA"] = "Stolen bases allowed while she was in the battery",
        ["CSB"] = "Runners caught stealing while she was in the battery",
        ["PB"] = "Passed balls",
    };

    public static string Define(string abbreviation) =>
        Terms.TryGetValue(abbreviation, out var definition)
            ? definition
            : throw new KeyNotFoundException($"No glossary entry for stat abbreviation '{abbreviation}'.");
}
