namespace WpblStats.Core.Domain;

/// <summary>
/// The provider's single-letter pitch codes. Meanings were verified against play
/// outcomes across the archive — the feed's own pitch_events labels are wrong for
/// two of the six codes (docs/api-recon.md caveat 13), so this table is authoritative.
/// </summary>
public static class PitchCodes
{
    /// <summary>
    /// The known codes in the order a legend lists them: the two ways an at-bat can go
    /// nowhere, then the two strikes, then the two ways it ends. Alphabetical would be
    /// an accident of the letters the provider happened to pick.
    /// </summary>
    private static readonly string[] Known = ["B", "K", "S", "F", "P", "H"];

    /// <summary>
    /// The distinct codes among <paramref name="codes"/>, in legend order. A code the
    /// provider invents sorts last rather than dropping out, so it is listed as
    /// unrecognised instead of appearing in a sequence with nothing to say what it is.
    /// </summary>
    public static IReadOnlyList<string> Legend(IEnumerable<string> codes) =>
        codes.Distinct(StringComparer.Ordinal)
            .OrderBy(code => Array.IndexOf(Known, code) is var rank && rank >= 0 ? rank : Known.Length)
            .ThenBy(code => code, StringComparer.Ordinal)
            .ToList();

    public static string Describe(string code) => code switch
    {
        "B" => "Ball",
        "K" => "Called strike",
        "S" => "Swinging strike",
        "F" => "Foul",
        "P" => "In play",
        "H" => "Hit by pitch",
        _ => $"Unknown pitch code '{code}'",
    };
}
