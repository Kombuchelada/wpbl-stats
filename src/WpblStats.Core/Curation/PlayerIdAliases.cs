using System.Collections.Frozen;
using System.Text.Json;

namespace WpblStats.Core.Curation;

/// <summary>
/// Which of the league's directory records each Presto player id belongs to — the one place
/// that says which ids are the same woman. The provider mints a new player id when a player
/// changes team and again for the postseason, and the directory's <c>stats_player_id</c>
/// names only one of them (docs/api-recon.md caveat 53), so without this every other id of
/// hers renders the feed's spelling of her name and none of her biography.
/// </summary>
/// <remarks>
/// The table is the checked-in <c>player-id-aliases.json</c> beside this file, embedded in
/// the assembly, rather than C#: <c>scripts/player-id-audit.sh</c> reads the same file to
/// list the ids it does not cover, and a second copy of it typed out for the script would
/// be one more thing to keep in step by hand.
/// <para>
/// Hand-curated, and keyed on ids at both ends. Nothing here or anywhere else at runtime
/// matches on names — the audit suggests candidates by name, and a person decides
/// (caveat 7: "join on the ids, never the names"). An id the table does not mention
/// belongs to the record that names it, if any does, which is the directory's own join.
/// </para>
/// <para>
/// A directory record that names an id itself wins over an alias for that id: the league's
/// own join is the authority, and the table only speaks for ids the league names nowhere.
/// <c>PlayerDirectoryIngestor</c> applies that rule within a directory page;
/// across pages the audit is what catches it, by reporting an alias the directory has
/// since made redundant.
/// </para>
/// </remarks>
public static class PlayerIdAliases
{
    private const string ResourceName = "WpblStats.Core.Curation.player-id-aliases.json";

    /// <summary>Every alias in the table, in the order the file lists them.</summary>
    public static IReadOnlyList<PlayerIdAlias> All { get; } = Load();

    private static readonly FrozenDictionary<string, PlayerIdAlias> ByProviderId =
        All.ToFrozenDictionary(alias => alias.ProviderId, StringComparer.Ordinal);

    private static readonly FrozenDictionary<DirectoryRecordKey, string[]> ByRecord =
        All.GroupBy(alias => alias.Record)
            .ToFrozenDictionary(group => group.Key, group => group.Select(alias => alias.ProviderId).ToArray());

    /// <summary>
    /// The directory record a provider id belongs to: its alias's record when the table has
    /// one, and otherwise the record that names the id itself — so every id of one woman
    /// maps to the same key, and an id nobody aliased maps to itself.
    /// </summary>
    public static DirectoryRecordKey DirectoryKeyFor(string providerId) =>
        ByProviderId.TryGetValue(providerId, out var alias)
            ? alias.Record
            : DirectoryRecordKey.ByStatsPlayerId(providerId);

    /// <summary>
    /// The provider ids aliased to a record, not counting the id the record names itself.
    /// Empty for a record the table does not mention.
    /// </summary>
    public static IReadOnlyList<string> AliasesOf(DirectoryRecordKey record) =>
        ByRecord.TryGetValue(record, out var providerIds) ? providerIds : [];

    private static IReadOnlyList<PlayerIdAlias> Load()
    {
        using var stream = typeof(PlayerIdAliases).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The alias table is not embedded as {ResourceName}.");
        using var document = JsonDocument.Parse(stream);

        var aliases = new List<PlayerIdAlias>();
        foreach (var entry in document.RootElement.GetProperty("aliases").EnumerateArray())
        {
            var providerId = Text(entry, "providerId");
            var statsPlayerId = Text(entry, "statsPlayerId");
            var slug = Text(entry, "slug");
            if (providerId.Length == 0 || (statsPlayerId.Length > 0) == (slug.Length > 0))
                throw Invalid($"entry for '{providerId}' must name its record by exactly one of statsPlayerId and slug");

            aliases.Add(new PlayerIdAlias(
                providerId,
                statsPlayerId.Length > 0
                    ? DirectoryRecordKey.ByStatsPlayerId(statsPlayerId)
                    : DirectoryRecordKey.BySlug(slug),
                Text(entry, "name"),
                Text(entry, "why")));
        }

        // Checked here rather than trusted, because every one of these is a hand edit away
        // and each would be silent at ingest: a second entry for an id would win or lose by
        // file order, and an alias onto an aliased id would point at a record that does not
        // name it.
        var aliased = new HashSet<string>(StringComparer.Ordinal);
        foreach (var alias in aliases)
        {
            if (!aliased.Add(alias.ProviderId))
                throw Invalid($"'{alias.ProviderId}' is aliased more than once");
        }

        foreach (var alias in aliases)
        {
            if (alias.Record.StatsPlayerId is { Length: > 0 } target && aliased.Contains(target))
                throw Invalid($"'{alias.ProviderId}' names its record by '{target}', which is itself an alias");
        }

        return aliases;
    }

    private static string Text(JsonElement entry, string property) =>
        entry.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!.Trim()
            : "";

    private static InvalidOperationException Invalid(string reason) =>
        new($"The player id alias table is invalid: {reason}.");
}

/// <summary>One extra provider id, and the directory record of the woman it belongs to.</summary>
/// <param name="Name">Her name, for the person reading the table. Never matched on.</param>
/// <param name="Why">Where the id comes from — the team and the phase it played under.</param>
public sealed record PlayerIdAlias(string ProviderId, DirectoryRecordKey Record, string Name, string Why);

/// <summary>
/// How one record of the league's player directory is found: by the
/// <c>stats_player_id</c> it carries, or by its slug when it carries none. Exactly one of
/// the two is set.
/// </summary>
public readonly record struct DirectoryRecordKey
{
    private DirectoryRecordKey(string statsPlayerId, string slug)
    {
        StatsPlayerId = statsPlayerId;
        Slug = slug;
    }

    /// <summary>The Presto player id the record names, or empty for a key by slug.</summary>
    public string StatsPlayerId { get; }

    /// <summary>The record's WordPress slug, or empty for a key by stats player id.</summary>
    public string Slug { get; }

    public static DirectoryRecordKey ByStatsPlayerId(string statsPlayerId) => new(statsPlayerId, "");

    public static DirectoryRecordKey BySlug(string slug) => new("", slug);

    public override string ToString() =>
        StatsPlayerId.Length > 0 ? $"stats_player_id {StatsPlayerId}" : $"slug {Slug}";
}
