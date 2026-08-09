namespace WpblStats.Core.Curation;

/// <summary>
/// Why a game's lines could not be proved, in a sentence a reader can act on. Two layers,
/// per ADR-0005: classification from the discrepancy shapes as the floor, and a curated
/// note keyed on the game id overlaying it where a person has actually worked the game out.
///
/// Both layers are needed because roughly half the shapes carry their cause and the rest
/// do not: <c>matches no rostered player</c> is this site's parser failing, <c>carries a
/// stat line but no id</c> is the feed's, but a bare <c>derived 9, boxscore 6</c> is
/// structurally ambiguous — and that shape is every discrepancy on the one game whose
/// cause is known in full. Classification alone would print "we have not established why"
/// precisely where we have.
///
/// A note **explains, it never corrects** (ADR-0005): nothing here changes a number, and a
/// well-explained line stays withheld. Notes self-expire — a game that reconciles leaves
/// the quarantine list and takes its note with it.
/// </summary>
public static class QuarantineCauses
{
    /// <summary>
    /// The curated notes, game provider id to prose. Editing one is a deploy, which is
    /// the trade-off ADR-0005 accepted against building storage that would look like the
    /// correction mechanism this deliberately is not.
    /// </summary>
    private static readonly Dictionary<string, string> Notes = new(StringComparer.Ordinal)
    {
        // api-recon caveat 24, verified against the live feed on 2026-08-09.
        ["qik38y6p8336rqzc"] =
            "The league's box score credits Peyton Coria with two innings of relief that " +
            "appear in no play of this game — she is named as the pitcher on none of them, " +
            "no narrative mentions her, and nothing records the change to her. All eleven " +
            "batters she faced are stamped with Kelsie Whitmore, the pitcher she relieved. " +
            "Those innings are missing from the play-by-play, which is the only complete " +
            "record the feed publishes, so neither pitcher's line can be rebuilt to match " +
            "the official one. The gap is in the feed rather than in this site's reading " +
            "of it, and no amount of re-reading recovers plays that were never published.",
    };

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
        if (Any(reasons, "matches no rostered player"))
            return "This site misread a play description and credited a stat to a name that " +
                "is on neither roster, which left the player who earned it short. The defect " +
                "is in this site's reading of the play-by-play, not in the league's data.";

        if (Any(reasons, "no boxscore entry"))
            return "This site credited stats to a player the official box score does not list " +
                "for this game, so a play was read as somebody it was not about. The defect is " +
                "in this site's reading of the play-by-play, not in the league's data.";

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

    private static bool Any(IReadOnlyList<string> reasons, string fragment) =>
        reasons.Any(reason => reason.Contains(fragment, StringComparison.Ordinal));
}
