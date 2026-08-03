namespace WpblStats.Core.Domain;

/// <summary>
/// The provider's single-letter pitch codes. Meanings were verified against play
/// outcomes across the archive — the feed's own pitch_events labels are wrong for
/// two of the six codes (docs/api-recon.md caveat 13), so this table is authoritative.
/// </summary>
public static class PitchCodes
{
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
