namespace WpblStats.Core.Curation;

/// <summary>
/// The curated fix for player names the provider corrupted upstream: diacritics arrive as
/// U+FFFD replacement characters in both the REST boxscore and the websocket frames, so no
/// amount of recapture recovers them (docs/api-recon.md, caveat 7).
/// </summary>
/// <remarks>
/// This is a display-time correction, deliberately. The archive stays byte-faithful, the
/// database keeps the provider's bytes, and play-by-play derivation keeps matching plays to
/// roster entries on the corrupted-but-consistent name strings the feed uses as its only
/// link between the two (plays carry no player ids). Correcting at ingest instead would
/// leave already-ingested rows stale — the ingest ledger means a snapshot is read once —
/// and would put a curated string on one side of a name match whose other side is raw.
///
/// It is also a stopgap. The real curation layer (issue #14) needs an editable store behind
/// authentication; until then one hard-coded entry beats publishing a mangled name, and the
/// shape here — key on the provider's player id, correct free text by exact string — is the
/// shape that layer has to support anyway.
/// </remarks>
public static class PlayerNameCorrections
{
    private static readonly Correction[] Corrections =
    [
        // Boston's Maïka Dumais. The feed serves "Ma��ka Dumais" — two replacement
        // characters where the ï belongs, the signature of a UTF-8 sequence decoded byte-wise.
        // Escaped rather than pasted: a bare U+FFFD is exactly the character an editor or a
        // careless round-trip is most likely to eat, and the match has to be exact.
        new("lx8fhakk17z85naw", "Ma\uFFFD\uFFFDka Dumais", "Maïka Dumais"),
    ];

    /// <summary>
    /// The name to display for a player, given the provider's id and the name it stored.
    /// Uncorrected players get their provider name back unchanged.
    /// </summary>
    public static string Name(string providerId, string providerName)
    {
        foreach (var correction in Corrections)
        {
            if (string.Equals(correction.ProviderId, providerId, StringComparison.Ordinal))
                return correction.Corrected;
        }

        return providerName;
    }

    /// <summary>
    /// Free text the provider composed around player names — play narratives, reconciliation
    /// discrepancies — with every corrupted name replaced. Text carrying no replacement
    /// character is returned as-is, which is every string but a handful.
    /// </summary>
    public static string InText(string text)
    {
        if (!text.Contains('\uFFFD'))
            return text;

        foreach (var correction in Corrections)
            text = text.Replace(correction.ProviderName, correction.Corrected, StringComparison.Ordinal);

        return text;
    }

    private readonly record struct Correction(string ProviderId, string ProviderName, string Corrected);
}
