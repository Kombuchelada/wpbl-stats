namespace WpblStats.Core.Curation;

/// <summary>
/// Why a game's lines could not be proved, in a sentence a reader can act on. Two layers,
/// per ADR-0005: classification from the discrepancy shapes as the floor, and a curated
/// note keyed on the game id overlaying it where a person has actually worked the game out.
///
/// Both layers are needed because roughly half the shapes carry their cause and the rest
/// do not: <c>matches no rostered player</c> and <c>is on neither roster</c> are the two
/// wordings of this site's parser failing, <c>carries a stat line but no id</c> is the
/// feed's, but a bare <c>derived 9, boxscore 6</c> is structurally ambiguous. Classification alone would print "we have not established why"
/// wherever a cause has been worked out by hand and the shapes cannot show it.
///
/// A note **explains, it never corrects** (ADR-0005): nothing here changes a number, and a
/// well-explained line stays withheld. Notes self-expire — a game that reconciles leaves
/// the quarantine list and takes its note with it. That is why the map below is empty:
/// the one note it ever held said Peyton Coria's relief innings were absent from the
/// play-by-play, and #89 found them under the wrong pitcher's name and reconciled the game.
/// </summary>
public static class QuarantineCauses
{
    /// <summary>
    /// The curated notes, game provider id to prose. Editing one is a deploy, which is
    /// the trade-off ADR-0005 accepted against building storage that would look like the
    /// correction mechanism this deliberately is not. Empty until a game needs one again.
    /// </summary>
    private static readonly Dictionary<string, string> Notes = new(StringComparer.Ordinal);

    /// <summary>The cause of this game's disagreement: the curated note if there is one, else the shape.</summary>
    public static string Explain(string gameProviderId, IReadOnlyList<string> reasons) =>
        Notes.GetValueOrDefault(gameProviderId) ?? Classify(reasons);

    /// <summary>
    /// What the discrepancy shapes alone establish. Matched on the reason strings because
    /// that is what a game stores — the subject a discrepancy carries decides what is
    /// withheld and is not kept afterwards. The strings are built in
    /// <c>Reconciliation</c>; changing one there means changing the fragment here.
    ///
    /// First match wins, most specific first: a game with a misread clause in it has that
    /// as its cause even when the wrong figures it produced show up as several shapes.
    /// </summary>
    private static string Classify(IReadOnlyList<string> reasons)
    {
        // Two wordings, one cause: a phantom read out of a clause reaches the roster
        // resolver when it carried a stat ("matches no rostered player") but is refused at
        // the mound when the clause was taken for a pitching change ("is on neither
        // roster"). Knowing only the first told a reader nothing was established about
        // `ppkwakaltuvio20t`, whose single discrepancy said in its own words that we had
        // misread a play (#147).
        if (Any(reasons, "matches no rostered player") || Any(reasons, "is on neither roster"))
            return "This site misread a play description and read part of it as a player's " +
                "name — one that is on neither roster — so a stat, or the pitching change " +
                "that decides whose stat it is, landed on nobody and left the player who " +
                "earned it short. The defect is in this site's reading of the play-by-play, " +
                "not in the league's data.";

        if (Any(reasons, "no boxscore entry"))
            return "This site credited stats to a player the official box score does not list " +
                "for this game, so a play was read as somebody it was not about. The defect is " +
                "in this site's reading of the play-by-play, not in the league's data.";

        // Ahead of "team totals", which is the shape these leave behind: an empty play
        // withholds whatever happened in it, and the only trace is a team's runs and hits
        // coming up short. Classified on its own the reader is told this site misread a
        // play it cannot name; classified here they are told the feed has a hole in it,
        // which is both true and the thing that decides whether waiting will fix it.
        if (Any(reasons, "no description and no batter"))
            return "The league's play-by-play has empty entries in it — plays the feed " +
                "opened and never filled in, so whatever happened in them was never " +
                "published. The rebuilt lines are short by exactly what those plays held. " +
                "The gap is in the feed, not in this site's reading of it, and the lines " +
                "stay withheld unless the league fills them in.";

        // Also ahead of "team totals", and for the same reason: a corrupted clause takes a
        // run or an out out of the derivation and the only trace downstream is a total
        // coming up short, which classifies as this site having misread a play it cannot
        // name. Here the play can be named and the clause quoted.
        if (Any(reasons, CorruptedClause))
            return "The league's play-by-play has a clause in it that was published " +
                "corrupted — a player's name printed twice with the verb that said what " +
                "she did missing — so whatever that clause recorded was never published. " +
                "The rebuilt lines are short by exactly what it held. The defect is in the " +
                "feed, not in this site's reading of it, and this site explains a gap like " +
                "that rather than guessing at the missing words, so the lines stay withheld " +
                "unless the league republishes the play.";

        if (Any(reasons, "carries a stat line but no id"))
            return "The league's box score lists a player with a stat line and no identifier, " +
                "so there is nobody to match her rebuilt line against. The gap is in the feed.";

        if (Any(reasons, "team totals"))
            return "The rebuilt team totals disagree with the official ones, so a play " +
                "somewhere in this game was read wrong without it being clear which. Nothing " +
                "here can be attributed to one player, so no line in the game is published.";

        return "The cause has not been established. Each figure below was rebuilt from the " +
            "play-by-play and does not match the official box score, and until it is known " +
            "which of the two is wrong the lines they name stay withheld.";
    }

    /// <summary>
    /// The fragment of the wording <c>GameDerivation</c> reports caveat 46's corrupted
    /// clause with. Public because the reconciliation gate exempts such a game from
    /// reconciling and asserts on this cause instead, so the two read the same string and
    /// fail together rather than one of them going quiet.
    /// </summary>
    public const string CorruptedClause = "published a corrupted clause";

    private static bool Any(IReadOnlyList<string> reasons, string fragment) =>
        reasons.Any(reason => reason.Contains(fragment, StringComparison.Ordinal));
}
