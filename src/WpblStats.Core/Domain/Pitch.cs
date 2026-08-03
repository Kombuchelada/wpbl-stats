namespace WpblStats.Core.Domain;

/// <summary>
/// One pitch of a play, unpacked from the play's pitch-code string. Carries only the
/// provider's code — meaning is derived via <see cref="PitchCodes"/>, never stored,
/// because the feed's own pitch labels are unreliable (docs/api-recon.md caveat 13).
/// </summary>
public class Pitch
{
    public int Id { get; set; }

    public int PlayId { get; set; }
    public Play? Play { get; set; }

    /// <summary>1-based pitch order within the play.</summary>
    public int Sequence { get; set; }

    /// <summary>Single-letter provider pitch code, e.g. "B", "K", "P".</summary>
    public string Code { get; set; } = "";
}
