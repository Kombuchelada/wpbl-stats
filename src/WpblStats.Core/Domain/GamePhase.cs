namespace WpblStats.Core.Domain;

/// <summary>
/// Which part of a season a game belongs to. A game belongs to exactly one, and no
/// published total ever spans two (ADR-0012).
/// </summary>
/// <remarks>
/// This is the site's own reading and not either provider's field. Presto's
/// <c>eventType.isPostSeason</c> is one input and the league's <c>game_type</c> taxonomy
/// is another, and <see cref="Curation.GamePhases"/> is where the two are read together
/// with a date; the same relation a <b>Superseded entry</b> has to the Archive, which is a
/// reading of what the provider said rather than a thing the provider says. Naming it
/// after either field would invite the next reader to gate on that field instead.
/// </remarks>
public enum GamePhase
{
    /// <summary>
    /// The season proper — the thirty games of the inaugural year, and the phase a game
    /// is in unless something says otherwise. First rather than merely default: every
    /// game the feed has ever served is one of these, so a row that arrives with no phase
    /// stated is overwhelmingly likely to be one too.
    /// </summary>
    RegularSeason,

    /// <summary>
    /// Everything after the regular season ends — both semi-final series and the
    /// Championship, which are told apart by <see cref="GameRound"/> and not here.
    /// </summary>
    Postseason,

    /// <summary>
    /// A game that counts towards nothing. Declared before there is one: the league's own
    /// taxonomy already carries the term (`exhibition`, id 46, zero posts), and a phase
    /// nothing can be classified into costs a line here, where one added later is a
    /// migration of every table that keys on phase. Nothing classifies into it today —
    /// see <see cref="Curation.GamePhases.Classify"/>, which says what would have to
    /// arrive first.
    /// </summary>
    Exhibition,
}
