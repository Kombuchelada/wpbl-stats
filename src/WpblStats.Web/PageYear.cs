using WpblStats.Core.Domain;

namespace WpblStats.Web;

/// <summary>
/// The one year an entity page shows, as the season each phase of it is drawn from. A
/// player's page and a club's both render one year (#19) as one section per phase
/// (ADR-0012), and this is the single rule for which season fills each section — and so
/// also which season's standings the home page shows, the regular season's (issue #239).
/// </summary>
/// <remarks>
/// The provider files a postseason under a season of its own (docs/api-recon.md caveat
/// 55) — "Womens Pro Baseball League Playoffs 2026" beside the 2026 regular season — so one
/// year is two seasons, and the highest season id alone would pick the playoffs and drop
/// the whole summer. So the season is chosen per phase: the latest held in that phase, and
/// never one older than the latest regular season held, which is what keeps last year's
/// playoffs from hanging under this year's summer. Season ids rise in the order the feed
/// first lists a season's games, so this assumes a playoffs season is created after its
/// regular season (caveat 55 again).
/// </remarks>
public sealed class PageYear
{
    private readonly IReadOnlyDictionary<GamePhase, int> _seasonOf;

    private PageYear(IReadOnlyDictionary<GamePhase, int> seasonOf)
    {
        _seasonOf = seasonOf;
        Sections = seasonOf
            .Where(section => section.Value != 0)
            .Select(section => (SeasonId: section.Value, Phase: section.Key))
            .ToList();
        SeasonIds = Sections.Select(section => section.SeasonId).Distinct().ToList();
    }

    /// <summary>
    /// The year shown for a subject that holds something in each of these
    /// <paramref name="held"/> season and phase pairs — a woman's season lines, a club's
    /// games.
    /// </summary>
    public static PageYear Of(IEnumerable<(int SeasonId, GamePhase Phase)> held)
    {
        var pairs = held.ToList();
        var latestRegularSeasonId = pairs
            .Where(h => h.Phase == GamePhase.RegularSeason)
            .Select(h => h.SeasonId)
            .DefaultIfEmpty(0)
            .Max();

        return new PageYear(Enum.GetValues<GamePhase>().ToDictionary(phase => phase, phase => pairs
            .Where(h => h.Phase == phase && h.SeasonId >= latestRegularSeasonId)
            .Select(h => h.SeasonId)
            .DefaultIfEmpty(0)
            .Max()));
    }

    /// <summary>
    /// The season <paramref name="phase"/> is shown from, or 0 where the subject holds
    /// nothing in it. The regular season's is the latest regular season held.
    /// </summary>
    public int SeasonOf(GamePhase phase) => _seasonOf[phase];

    /// <summary>Each phase shown, with its season, in the order the enum declares them.</summary>
    public IReadOnlyList<(int SeasonId, GamePhase Phase)> Sections { get; }

    /// <summary>Every season the year draws on, which is one or two.</summary>
    public IReadOnlyList<int> SeasonIds { get; }

    /// <summary>
    /// Whether something of this season and phase is in the year — in the section of its
    /// phase, that is, and so in none of the others.
    /// </summary>
    public bool Shows(int seasonId, GamePhase phase) => seasonId != 0 && seasonId == _seasonOf[phase];

    /// <inheritdoc cref="Shows(int, GamePhase)"/>
    public bool Shows(Game game) => Shows(game.SeasonId, game.Phase);
}
