namespace WpblStats.Core.Domain;

public class Game
{
    public int Id { get; set; }

    /// <summary>Presto's opaque game id — the upsert key.</summary>
    public required string ProviderId { get; set; }

    public int SeasonId { get; set; }
    public Season? Season { get; set; }

    public int HomeTeamId { get; set; }
    public Team? HomeTeam { get; set; }

    public int AwayTeamId { get; set; }
    public Team? AwayTeam { get; set; }

    /// <summary>Provider status string, e.g. "Not Started", "In Progress - Top of 3rd", "Final - Weather Delay".</summary>
    public string Status { get; set; } = "";

    public string GameType { get; set; } = "";
    public bool CountsInStandings { get; set; }

    /// <summary>
    /// Which part of the season this game belongs to, and the column no published total
    /// may span two of (ADR-0012, issue #212). It is the site's reading of
    /// <see cref="GameType"/>, <see cref="IsPostSeason"/> and
    /// <see cref="ScheduledStart"/> against <see cref="Season.RegularSeasonEnd"/> —
    /// <see cref="Curation.GamePhases.Classify"/> holds the order they are read in — and
    /// it is not any of them.
    /// </summary>
    /// <remarks>
    /// Stored rather than computed, which is the part worth defending. A computed property
    /// would need the season loaded wherever a total is read, and the aggregator that
    /// actually needs this filters in SQL over rows it never materialises. The cost is
    /// that the value is only as fresh as the last games-index snapshot: it is written by
    /// <c>GamesIndexIngestor</c> on every one of them, which is every few minutes, and is
    /// not rewritten when a league record moves the boundary underneath it until the next
    /// one lands.
    /// </remarks>
    public GamePhase Phase { get; set; }

    /// <summary>
    /// Which round of the postseason this game is, once anything can say. Null on every
    /// row: <see cref="GameRound"/> carries why it exists before anything writes it, and
    /// why it is a separate axis from <see cref="Phase"/> rather than more values of it.
    /// </summary>
    public GameRound? Round { get; set; }

    /// <summary>
    /// Whether a season total may count this game: the provider counts it toward the
    /// standings, and it is over. Named and shared because two places have to agree about
    /// it by construction — <c>SeasonAggregator</c>, which sums the official fielding
    /// lines, and the fielding game log under the total it produces. A log row the total
    /// did not count reads as an arithmetic error, and a comment asking two call sites to
    /// stay in step is weaker than one property they both read.
    /// <para>
    /// The derived aggregates do not use it and do not need to: their lines exist only for
    /// a final game, so the second half is already true wherever they look.
    /// </para>
    /// </summary>
    public bool CountsTowardSeasonTotals => CountsInStandings && GameStatus.IsFinal(Status);

    /// <summary>
    /// When the game starts — the provider's <c>scheduled_start</c> corrected at ingest,
    /// because the feed renders it through the entry's own time zone and most entries
    /// carry a default zone the game is not played in, putting the start an hour early
    /// (api-recon caveat 22, <see cref="Curation.ScheduledStartCorrection"/>). The zone it
    /// was corrected against is <see cref="TimeZone"/>, kept verbatim.
    /// </summary>
    public DateTimeOffset? ScheduledStart { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>
    /// Venue context as the provider hand-typed it per event — filled for only some
    /// games, inconsistent when filled ("Robin Roberts" / "Robin Roberts Stadium",
    /// "Il" / "Illinois"), and kept verbatim rather than normalized (api-recon caveat 5).
    /// Every game of the inaugural season is at Robin Roberts Stadium regardless.
    /// </summary>
    public string Venue { get; set; } = "";
    public string VenueAddress { get; set; } = "";
    public string VenueCity { get; set; } = "";
    public string VenueState { get; set; } = "";
    public string VenueZip { get; set; } = "";

    /// <summary>
    /// The stadium as the league publishes it, which is the one that gets rendered: the
    /// fields above are the feed's hand-typed strings and are blank far more often than
    /// not (issue #76). Null until the league's game record for this game has been
    /// ingested, or for a game it has no record of.
    /// </summary>
    public int? LeagueVenueId { get; set; }

    public Venue? LeagueVenue { get; set; }

    /// <summary>
    /// IANA time zone of the event. The provider defaults it to America/New_York and
    /// corrects it to the venue's zone only on entries someone filled in — don't render
    /// local times from it without a better source.
    /// </summary>
    public string TimeZone { get; set; } = "";

    /// <summary>
    /// The feed's only structured weather fact, and the durable one: a game that ended
    /// after a rain delay read "Final - Weather Delay" for five days and then plain
    /// "Final", while this flag stayed true (api-recon caveat 16).
    /// </summary>
    public bool IsWeatherDelay { get; set; }

    /// <summary>
    /// The provider's own word on the postseason, which it has never once said: false on
    /// all fifty-nine games it has served, the eleven postseason fixtures included. It is
    /// the first signal <see cref="Phase"/> is read from all the same, because the day the
    /// feed starts setting it, it is right and a date is a guess (ADR-0012).
    /// </summary>
    public bool IsPostSeason { get; set; }

    public bool IsSuspended { get; set; }
    public bool IsNoContest { get; set; }

    /// <summary>The provider's free-text event note. Empty on every entry archived so far.</summary>
    public string Notes { get; set; } = "";

    /// <summary>
    /// When the league says the game starts — its own wall clock in its own zone, which is
    /// the pair the feed renders wrongly (api-recon caveat 22). This is the authority
    /// <see cref="ScheduledStart"/> prefers when there is one;
    /// <see cref="Curation.GameStart"/> holds the precedence.
    /// </summary>
    public DateTimeOffset? LeagueStart { get; set; }

    /// <summary>
    /// Whether tickets are on sale, as the league's own word — <c>on_sale</c> is the only
    /// value seen. Stored verbatim rather than as a flag: it is their vocabulary, and a
    /// second value would otherwise arrive as a silent false.
    /// </summary>
    public string TicketStatus { get; set; } = "";

    /// <summary>Where to buy a ticket, per game. Their ticketing partner, not us.</summary>
    public string TicketUrl { get; set; } = "";

    /// <summary>
    /// Where to watch. Both are near-constant across the schedule — the YouTube link is
    /// the league's channel on every record and the ESPN+ one is a catalog page on all but
    /// two — so they are a service to a reader, not a fact about a game.
    /// </summary>
    public string WatchEspnPlusUrl { get; set; } = "";

    public string WatchYouTubeUrl { get; set; } = "";

    /// <summary>The game's page on the league's own site — the credit link.</summary>
    public string LeagueProfileUrl { get; set; } = "";

    /// <summary>The provider's <c>updated_at</c> — games get corrected post-hoc, so track their clock.</summary>
    public DateTimeOffset? SourceUpdatedAt { get; set; }

    /// <summary>The <c>source_updated_at</c> of the newest boxscore snapshot ingested for this game.</summary>
    public DateTimeOffset? BoxscoreUpdatedAt { get; set; }

    /// <summary>
    /// The Archive key of the games-index snapshot this game's schedule row came from.
    /// Null only for rows ingested before provenance was recorded; every ingest since
    /// stamps it (issue #17).
    /// </summary>
    [Provenance]
    public string? GamesIndexSnapshotKey { get; set; }

    /// <summary>
    /// The Archive key of the boxscore snapshot this game's stat lines came from. The
    /// newest snapshot wins wholesale — lines, plays, linescores, and the derived lines
    /// the aggregates are built from are all rewritten from one payload — so this one key
    /// is the provenance of every number the game contributes to the site. Null until a
    /// boxscore has been ingested.
    /// </summary>
    [Provenance]
    public string? BoxscoreSnapshotKey { get; set; }

    public int HomeScore { get; set; }
    public int AwayScore { get; set; }

    /// <summary>
    /// The game that replaced this entry, when the provider abandoned it at first pitch and
    /// minted a new id for the fixture (api-recon caveat 2). Null on every entry that is
    /// still the game — which is all of them until the fork happens, because before it
    /// there is no other entry to be. A superseded entry is kept rather than deleted: it
    /// is a real thing the provider said, and the derived state is a reading of the
    /// Archive rather than an edit of it (ADR-0006). It is not rendered, and its box score
    /// URL redirects here.
    /// </summary>
    public int? SupersededByGameId { get; set; }

    public Game? SupersededBy { get; set; }

    /// <summary>
    /// Whether the league's own game records named this row by <c>stats_game_id</c> — their
    /// statement, once the game is final, of which entry was played. It decides a fork
    /// wherever it exists, so <see cref="Curation.SupersededEntries"/> has to know at
    /// resolve time which row the league pointed at; <see cref="LeagueStart"/> and the rest
    /// are written on a date-and-teams match too and so cannot say.
    /// </summary>
    public bool IsLeagueConfirmed { get; set; }

    /// <summary>
    /// The reconciliation discrepancies of the newest final boxscore, when there are
    /// any. A non-empty list quarantines the game: its derived lines are dropped and it
    /// is excluded from every aggregate until a corrected snapshot reconciles.
    /// </summary>
    public List<string> QuarantineReasons { get; set; } = [];

    public bool IsQuarantined => QuarantineReasons.Count > 0;

    /// <summary>
    /// Plate appearances the official box score credits to a different player than the
    /// play-by-play named, one sentence each, and empty on every ordinary game. A game
    /// reconciles on the strength of these, so the game's own page says so out loud —
    /// see <see cref="Derived.SubstitutedBatters"/> and ADR-0010.
    /// </summary>
    public List<string> Reattributions { get; set; } = [];

    public bool IsSuperseded => SupersededByGameId is not null;
}
