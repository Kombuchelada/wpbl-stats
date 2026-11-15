namespace WpblStats.Core.Curation;

/// <summary>
/// Why a game's lines could not be proved, in a sentence a reader can act on, and whose
/// fault it says the disagreement is. Two layers, per ADR-0005: classification from the
/// discrepancy shapes as the floor, and a curated note keyed on the game id overlaying it
/// where a person has actually worked the game out.
///
/// Both layers are needed because roughly half the shapes carry their cause and the rest
/// do not: <c>matches no rostered player</c> and <c>is on neither roster</c> are the two
/// wordings of this site's parser failing, <c>carries a stat line but no id</c> is the
/// feed's, but a bare <c>derived 9, boxscore 6</c> is structurally ambiguous. Classification alone would print "we have not established why"
/// wherever a cause has been worked out by hand and the shapes cannot show it.
///
/// A note **explains, it never corrects** (ADR-0005): nothing here changes a number, and a
/// well-explained line still publishes the league's figures rather than this site's. Notes
/// self-expire — a game that reconciles leaves the quarantine list and takes its note with
/// it. That is why the map below is empty:
/// the one note it ever held said Peyton Coria's relief innings were absent from the
/// play-by-play, and #89 found them under the wrong pitcher's name and reconciled the game.
///
/// Since ADR-0011 this is also load-bearing for the release gate: the archive gate
/// (<c>scripts/check.sh</c>, which <c>scripts/ship.sh</c> requires, ADR-0013) blocks a deploy on a disagreement attributed to <see cref="Attribution.ThisSite"/> and
/// on nothing else. That is why the prose and the attribution come out of one list rather
/// than two — a fragment the gate knows and the reader's sentence does not, or the reverse,
/// would let a game be blamed on the feed at <c>/quarantine</c> while blocking main as ours,
/// or ship as the feed's while a reader is told this site misread the play.
/// </summary>
public static class QuarantineCauses
{
    /// <summary>
    /// The curated notes, game provider id to prose and the attribution that prose claims.
    /// Editing one is a deploy, which is the trade-off ADR-0005 accepted against building
    /// storage that would look like the correction mechanism this deliberately is not.
    /// Empty until a game needs one again.
    ///
    /// A note carries its attribution because it replaces the sentence the reader is given
    /// and must therefore answer for it: the archive gate asserts that a game excused from
    /// reconciling is one whose reader is told the feed's, and a note that quietly said
    /// otherwise would break that assertion rather than slip past it.
    ///
    /// So a note can fail the gate and cannot pass one: what blocks a release is
    /// <see cref="AttributionOfShape"/>, which never consults this map, and a note that
    /// overclaims fails the separate assertion that the reader is told the truth. Nothing
    /// a person writes here can unblock anything.
    /// </summary>
    private static readonly Dictionary<string, Note> Notes = new(StringComparer.Ordinal);

    /// <summary>The cause of this game's disagreement: the curated note if there is one, else the shape.</summary>
    public static string Explain(string gameProviderId, IReadOnlyList<string> reasons) =>
        Notes.TryGetValue(gameProviderId, out var note) ? note.Prose : Classify(reasons)?.Explanation ?? Unestablished;

    /// <summary>
    /// Whose reading the sentence <see cref="Explain"/> hands the reader lays this game's
    /// disagreement at. Selected the same way and from the same list, so the two cannot
    /// drift: what a game is blamed on and what a game is told are one decision.
    /// </summary>
    public static Attribution AttributionOf(string gameProviderId, IReadOnlyList<string> reasons) =>
        Notes.TryGetValue(gameProviderId, out var note)
            ? note.Attribution
            : Classify(reasons)?.Attribution ?? Attribution.Unattributed;

    /// <summary>
    /// Whether a game's disagreement is one this site may still have to answer for: laid at
    /// <see cref="Attribution.ThisSite"/>, or at nobody, which is the shape where whose
    /// reading is wrong has not been worked out yet. False for a game with nothing
    /// disagreeing at all, and false for the league's own defect.
    ///
    /// <para>
    /// This is the quarantine switch's threshold and the investigation session's (#171).
    /// Before ADR-0011 every disagreement held stat lines back, so every one of them was
    /// worth an email within seconds and a session on Homelab. Now a defect in the league's
    /// play-by-play costs a reader nothing — the lines it names publish the league's own
    /// figures, and <c>/quarantine</c> explains why — so there is nothing for an
    /// investigation to establish and nothing a commit here could fix. What is left is the
    /// half that may be ours, and for the unattributed part of it working out which is
    /// exactly what the session is for.
    /// </para>
    ///
    /// <para>
    /// Note-aware, unlike the archive gate's <see cref="AttributionOfShape"/>, and
    /// deliberately: what a note can do here is stop an investigation into a question a
    /// person has already answered, which is the opposite of unblocking a release on their
    /// say-so. The switch names the game with <see cref="Explain"/>'s sentence beside it,
    /// so both come from the same layer and the alert cannot blame the feed while the
    /// reader is told this site misread the play.
    /// </para>
    /// </summary>
    public static bool MayBeThisSites(string gameProviderId, IReadOnlyList<string> reasons) =>
        reasons.Count > 0 && AttributionOf(gameProviderId, reasons) is not Attribution.TheFeed;

    /// <summary>
    /// Whose reading one disagreement's shape attributes it to, on its own — no notes, no
    /// game. This is what the archive gate reads (ADR-0011): a shape it cannot place is
    /// <see cref="Attribution.Unattributed"/> and passes, because roughly half of real
    /// disagreements are a bare figure comparison and failing closed on those would leave
    /// the gate exactly as blocking as the one it replaced.
    ///
    /// Named apart from the two-argument overload because they answer different questions
    /// off the same word: this one is the machine's, and what it decides is whether a
    /// release is blocked; the other is the reader's, and what it decides is what a page
    /// says.
    /// </summary>
    public static Attribution AttributionOfShape(string reason) =>
        Causes.FirstOrDefault(c => c.Matches(reason))?.Attribution ?? Attribution.Unattributed;

    /// <summary>
    /// What the discrepancy shapes alone establish. Matched on the reason strings because
    /// that is what a game stores — the subject a discrepancy carries decides which lines
    /// fall back to the league's figures, and is not kept afterwards. The strings are built
    /// in <c>Reconciliation</c>; changing one there means changing the fragment here.
    ///
    /// First match wins, most specific first: a game with a misread clause in it has that
    /// as its cause even when the wrong figures it produced show up as several shapes.
    /// Null when no shape places it, which is <see cref="Unestablished"/>'s case.
    /// </summary>
    private static Cause? Classify(IReadOnlyList<string> reasons) =>
        Causes.FirstOrDefault(c => reasons.Any(c.Matches));

    /// <summary>
    /// The causes a shape can establish, in the order they are tried. Order is meaning
    /// here, not tidiness — see the notes on the entries that have to outrank the ones
    /// below them.
    /// </summary>
    private static readonly Cause[] Causes =
    [
        // Two wordings, one cause: a phantom read out of a clause reaches the roster
        // resolver when it carried a stat ("matches no rostered player") but is refused at
        // the mound when the clause was taken for a pitching change ("is on neither
        // roster"). Knowing only the first told a reader nothing was established about
        // `ppkwakaltuvio20t`, whose single discrepancy said in its own words that we had
        // misread a play (#147).
        new(Attribution.ThisSite,
            "This site misread a play description and read part of it as a player's " +
            "name — one that is on neither roster — so a stat, or the pitching change " +
            "that decides whose stat it is, landed on nobody and left the player who " +
            "earned it short. The defect is in this site's reading of the play-by-play, " +
            "not in the league's data.",
            "matches no rostered player", "is on neither roster"),

        new(Attribution.ThisSite,
            "This site credited stats to a player the official box score does not list " +
            "for this game, so a play was read as somebody it was not about. The defect is " +
            "in this site's reading of the play-by-play, not in the league's data.",
            "no boxscore entry"),

        // Ahead of "team totals", which is the shape these leave behind: an empty play
        // withholds whatever happened in it, and the only trace is a team's runs and hits
        // coming up short. Classified on its own the reader is told this site misread a
        // play it cannot name; classified here they are told the feed has a hole in it,
        // which is both true and the thing that decides whether waiting will fix it.
        new(Attribution.TheFeed,
            "The league's play-by-play has empty entries in it — plays the feed " +
            "opened and never filled in, so whatever happened in them was never " +
            "published. The rebuilt lines are short by exactly what those plays held. " +
            "The gap is in the feed, not in this site's reading of it, and those lines " +
            "publish the league's own figures unless the league fills the plays in.",
            "no description and no batter"),

        // Also ahead of "team totals", and for the same reason: a corrupted clause takes a
        // run or an out out of the derivation and the only trace downstream is a total
        // coming up short, which classifies as this site having misread a play it cannot
        // name. Here the play can be named and the clause quoted.
        new(Attribution.TheFeed,
            "The league's play-by-play has a clause in it that was published " +
            "corrupted — a player's name printed twice with the verb that said what " +
            "she did missing — so whatever that clause recorded was never published. " +
            "The rebuilt lines are short by exactly what it held. The defect is in the " +
            "feed, not in this site's reading of it, and this site explains a gap like " +
            "that rather than guessing at the missing words, so those lines publish the " +
            "league's own figures unless the league republishes the play.",
            CorruptedClause),

        new(Attribution.TheFeed,
            "The league's box score lists a player with a stat line and no identifier, " +
            "so there is nobody to match her rebuilt line against. The gap is in the feed.",
            "carries a stat line but no id"),

        // Unattributed for all that it has a sentence of its own: the sentence says a play
        // was read wrong without saying which, and "without saying which" is the whole of
        // what is known. Reading it as this site's would put every game with a short team
        // total back in front of the gate, which is the case ADR-0011 measured and let
        // through.
        new(Attribution.Unattributed,
            "The rebuilt team totals disagree with the official ones, so a play " +
            "somewhere in this game was read wrong without it being clear which. Nothing " +
            "here can be attributed to one player, so every line in the game publishes " +
            "the league's own figures rather than this site's.",
            "team totals"),
    ];

    /// <summary>What a reader is told when no shape places the disagreement at all.</summary>
    private const string Unestablished =
        "The cause has not been established. Each figure below was rebuilt from the " +
        "play-by-play and does not match the official box score, and until it is known " +
        "which of the two is wrong the lines they name publish the league's figures " +
        "rather than this site's.";

    /// <summary>
    /// The fragment of the wording <c>GameDerivation</c> reports caveat 46's corrupted
    /// clause with. Public because the reconciliation gate counts such clauses off the
    /// payload and asserts the derivation reported exactly that many, so the two read the
    /// same string and fail together rather than one of them going quiet.
    /// </summary>
    public const string CorruptedClause = "published a corrupted clause";

    /// <summary>
    /// One cause a discrepancy shape can establish: the fragments that identify it, the
    /// sentence a reader is given for it, and whose reading it is laid at.
    /// </summary>
    private sealed record Cause(Attribution Attribution, string Explanation, params string[] Fragments)
    {
        public bool Matches(string reason) =>
            Fragments.Any(fragment => reason.Contains(fragment, StringComparison.Ordinal));
    }

    /// <summary>A curated note and the attribution its prose claims.</summary>
    private sealed record Note(Attribution Attribution, string Prose);
}

/// <summary>
/// Whose reading a disagreement is laid at. The release gate of ADR-0011 blocks on
/// <see cref="ThisSite"/> alone: a defect in the league's feed is not something a deploy
/// of this site can fix, and an <see cref="Unattributed"/> shape carries no claim either
/// way and becomes a nightly-sweep finding instead of a red job.
/// </summary>
public enum Attribution
{
    /// <summary>The shape says nothing about which side is wrong — a bare <c>derived 9, boxscore 6</c>.</summary>
    Unattributed,

    /// <summary>This site misread the play-by-play. The one thing that still blocks a release.</summary>
    ThisSite,

    /// <summary>The league published something no reading of it recovers.</summary>
    TheFeed,
}
