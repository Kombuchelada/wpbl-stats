using WpblStats.Core.Domain;

namespace WpblStats.Core.Curation;

/// <summary>
/// Which of two schedule entries for the same fixture is the game. The provider abandons a
/// game's original entry shortly before first pitch and mints a new id for the one that is
/// actually played, never touching the original again, so it reads <c>Not Started</c> for
/// ever (api-recon caveat 2). This decides which entry the site renders and which it marks
/// as superseded (ADR-0006, issue #16).
/// </summary>
/// <remarks>
/// Sited here beside <see cref="GameStart"/> for the reason that class states: two
/// ingestors write the inputs — the games index every poll, the league's game records once
/// a day — so the rule lives with neither of them.
/// <para>
/// It is a pass over the whole set rather than a decision per entry, and it recomputes the
/// mapping from scratch on every run rather than latching. Recomputation is what makes it
/// self-healing: a call made from the feed's clock alone during the half hour when both
/// entries read <c>Not Started</c> is revised the moment the league publishes its ruling.
/// </para>
/// </remarks>
public static class SupersededEntries
{
    /// <summary>
    /// How far two entries' scheduled starts may sit apart and still be the same fixture.
    /// The seven observed forks differ by nothing or an hour; the extra hour of slack is the
    /// zone artefact of caveat 22, which <see cref="ScheduledStartCorrection"/> applies to
    /// an entry that names a zone and not to one that does not, so a pair can be pulled an
    /// hour apart by the correction itself. The league's own two-game dates run 13:00 and
    /// 18:30 local — 5.5 hours — so no real doubleheader comes near this.
    /// </summary>
    private static readonly TimeSpan SameFixtureWindow = TimeSpan.FromHours(2);

    /// <summary>
    /// Recomputes <see cref="Game.SupersededByGameId"/> across every game given, in place.
    /// The caller saves.
    /// </summary>
    /// <param name="games">
    /// Every game of every season — the whole set, because this is a set-level rule and an
    /// entry can only be judged against the other entries for its fixture. Each of them must
    /// already hold a key: the reference this writes is written as a key rather than as a
    /// navigation, so that clearing it and setting it are the same kind of edit and neither
    /// depends on whether the caller happened to load the navigation.
    /// </param>
    /// <param name="gamesCarryingStats">
    /// Ids of games that hold a stat line of any kind. The tier-2 guard below refuses to
    /// hide one of these whatever the clock says, which is what makes an inference from the
    /// feed's own clock safe to act on.
    /// </param>
    public static void Resolve(IReadOnlyCollection<Game> games, IReadOnlySet<int> gamesCarryingStats)
    {
        // Stated rather than left to fail as a foreign-key violation three layers down, which
        // is what an unsaved row would otherwise become: this writes a key, so it needs the
        // rows to have one.
        if (games.Any(game => game.Id == 0))
            throw new ArgumentException(
                "Superseded-entry resolution needs saved rows: every game must hold a key.",
                nameof(games));

        // Cleared first, not adjusted: the whole mapping is rebuilt from the current state
        // of the rows, so a call this pass disagrees with is reversed rather than kept.
        foreach (var game in games)
            game.SupersededByGameId = null;

        foreach (var fixture in Fixtures(games))
        {
            if (Survivor(fixture) is not { } survivor)
                continue;

            foreach (var entry in fixture)
            {
                if (ReferenceEquals(entry, survivor))
                    continue;

                if (survivor.IsLeagueConfirmed || MayBeSuperseded(entry, gamesCarryingStats))
                    entry.SupersededByGameId = survivor.Id;
            }
        }
    }

    /// <summary>
    /// The entries grouped by the fixture they claim to be: one season, one unordered pair
    /// of teams, starts within <see cref="SameFixtureWindow"/> of each other.
    /// </summary>
    /// <remarks>
    /// Team ids are read from the stored rows rather than from any incoming payload, which
    /// is the only thing that works for the Aug 2 entry: it now arrives from the provider
    /// with blank team ids and is skipped at parse (caveat 3), so its row holds the last
    /// good values and nothing newer will ever reach it. An entry with no start is left in
    /// a group of its own — nothing says which fixture it is, and a guess would be worse
    /// than rendering it.
    /// </remarks>
    private static IEnumerable<List<Game>> Fixtures(IReadOnlyCollection<Game> games)
    {
        var pairs = games
            .Where(game => game.ScheduledStart is not null)
            .GroupBy(game => (
                game.SeasonId,
                Home: Math.Min(game.HomeTeamId, game.AwayTeamId),
                Away: Math.Max(game.HomeTeamId, game.AwayTeamId)));

        foreach (var pair in pairs)
        {
            // Single-linkage over the sorted starts: an entry joins the cluster it is
            // within the window of. The chain that could in principle walk a whole day
            // apart in two-hour steps needs entries every two hours for one fixture, which
            // is not a shape the feed has ever served.
            var cluster = new List<Game>();
            foreach (var game in pair.OrderBy(game => game.ScheduledStart))
            {
                if (cluster.Count > 0 &&
                    (game.ScheduledStart!.Value - cluster[^1].ScheduledStart!.Value) > SameFixtureWindow)
                {
                    yield return cluster;
                    cluster = [];
                }

                cluster.Add(game);
            }

            yield return cluster;
        }
    }

    /// <summary>
    /// The entry that is the game, or null when nothing in the set says which.
    /// </summary>
    /// <remarks>
    /// Two tiers. The league's own records name the entry that was played once a game is
    /// final, which is an external statement of fact rather than an inference of ours, so it
    /// wins wherever it exists. Two league-confirmed entries in one group would mean the
    /// league is calling both of them games, and then nothing here is entitled to hide
    /// either.
    /// <para>
    /// Otherwise the feed's own clock: the replacement is born carrying a newer
    /// <c>updated_at</c> than the abandoned entry's last touch, and the abandoned entry is
    /// never touched again. That held across all seven observed forks, the tightest margin
    /// being eight minutes. A tie, or a set where the newest entry has no clock at all, is
    /// no answer.
    /// </para>
    /// </remarks>
    private static Game? Survivor(List<Game> fixture)
    {
        if (fixture.Count < 2)
            return null;

        var confirmed = fixture.Where(game => game.IsLeagueConfirmed).ToList();
        if (confirmed.Count > 0)
            return confirmed.Count == 1 ? confirmed[0] : null;

        // An entry with no clock is not the oldest, it is unreadable, and one of those in the
        // set means the set has no answer. `updated_at` is genuinely nullable — the games
        // index keeps the stored value when a snapshot omits it — so a replacement first
        // served without one would otherwise be superseded by the entry it replaced, which
        // is the worst direction to be wrong in.
        if (fixture.Any(game => game.SourceUpdatedAt is null))
            return null;

        var byClock = fixture.OrderByDescending(game => game.SourceUpdatedAt).ToList();
        return byClock[0].SourceUpdatedAt > byClock[1].SourceUpdatedAt ? byClock[0] : null;
    }

    /// <summary>
    /// Whether an entry the feed's clock has ruled against may be hidden on that evidence
    /// alone: it has to have gone nowhere and carry nothing.
    /// </summary>
    /// <remarks>
    /// This guard is what makes tier 2 safe to ship. An older clock is a good reason to
    /// believe an entry was abandoned and a poor reason to hide a game — so an entry that
    /// has progressed past <c>Not Started</c>, or scored, or produced a stat line, stays on
    /// the schedule whatever the clock says. Only the league's own ruling overrides it,
    /// because that is a fact about the fixture rather than a reading of the feed.
    /// </remarks>
    private static bool MayBeSuperseded(Game entry, IReadOnlySet<int> gamesCarryingStats) =>
        GameStatus.IsNotStarted(entry.Status) &&
        entry.HomeScore == 0 &&
        entry.AwayScore == 0 &&
        !gamesCarryingStats.Contains(entry.Id);
}
