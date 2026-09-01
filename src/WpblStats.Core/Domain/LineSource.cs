namespace WpblStats.Core.Domain;

/// <summary>
/// Which record a published stat line's figures came from (ADR-0011). The atom is one
/// player's batting or pitching in one game: the same game can publish one line of each.
/// </summary>
public enum LineSource
{
    /// <summary>
    /// Rebuilt from the play-by-play and proved against the official box score — what
    /// every published line was before ADR-0011, and what most of them still are.
    /// </summary>
    Derived,

    /// <summary>
    /// The league's own figure, published because the derivation could not be proved.
    /// Not a repair and not a correction: nothing here is computed by this site except
    /// <see cref="PublishedBattingLine.PlateAppearances"/>, which the official line
    /// does not carry.
    /// </summary>
    League,
}
