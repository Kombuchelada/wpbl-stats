namespace WpblStats.Core.Domain;

/// <summary>
/// Marks a property as Provenance — the Archive key of the Snapshot a row's values were
/// read from (CONTEXT.md, "Provenance"). It records where a number came from, never what
/// the number is, so it is written on every ingest but excluded from the data version's
/// change check: capture stamps a fresh key every poll, and counting those as changes
/// invalidated every cached page once a minute regardless of the league (issue #94,
/// ADR-0007).
/// </summary>
/// <remarks>
/// Put this on any column that names a captured response rather than describing the game.
/// Nothing enforces it beyond <see cref="T:WpblStats.Data.DataVersions"/> reading it, so a
/// new provenance column without it is simply back to bumping the version every minute.
/// </remarks>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ProvenanceAttribute : Attribute;
