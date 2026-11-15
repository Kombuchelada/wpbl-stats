using System.Collections.Frozen;
using System.Text.Json;
using WpblStats.Core.League;

namespace WpblStats.Core.Curation;

/// <summary>
/// Which club each Presto team id belongs to — the one place that says which ids are the
/// same club. The provider files the postseason under a season of its own and gives every
/// club a new team id for it, and the league's <c>wpbl_team</c> record names only the
/// regular season's (docs/api-recon.md caveat 55), so without this a club's postseason id
/// has none of the league's data and a page of its own.
/// </summary>
/// <remarks>
/// The table is the checked-in <c>team-id-aliases.json</c> beside this file, embedded the
/// way <see cref="PlayerIdAliases"/>'s is and for its reason: <c>scripts/player-id-audit.sh</c>
/// reads the same file. A separate table rather than rows in that one, because the target
/// differs in kind — a <c>stats_team_id</c>, never a slug.
/// <para>
/// The canonical id is the one the league's record names, which needs no rule the way a
/// woman's does (<c>CanonicalPlayers</c>): every club has a record, and every record names
/// an id. So an id the table does not mention is its own club's canonical id.
/// </para>
/// </remarks>
public static class TeamIdAliases
{
    private const string ResourceName = "WpblStats.Core.Curation.team-id-aliases.json";

    /// <summary>Every alias in the table, in the order the file lists them.</summary>
    public static IReadOnlyList<TeamIdAlias> All { get; } = Load();

    private static readonly FrozenDictionary<string, string> CanonicalByProviderId =
        All.ToFrozenDictionary(alias => alias.ProviderId, alias => alias.StatsTeamId, StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string[]> ByStatsTeamId =
        All.GroupBy(alias => alias.StatsTeamId, StringComparer.Ordinal)
            .ToFrozenDictionary(
                group => group.Key,
                group => group.Select(alias => alias.ProviderId).ToArray(),
                StringComparer.Ordinal);

    /// <summary>
    /// The club's canonical team id: the <c>stats_team_id</c> an alias names, and
    /// otherwise the id itself.
    /// </summary>
    public static string CanonicalOf(string providerId) =>
        CanonicalByProviderId.TryGetValue(providerId, out var statsTeamId) ? statsTeamId : providerId;

    /// <summary>
    /// The provider ids aliased to a <c>stats_team_id</c>, not counting that id itself.
    /// Empty for an id the table does not mention.
    /// </summary>
    public static IReadOnlyList<string> AliasesOf(string statsTeamId) =>
        ByStatsTeamId.TryGetValue(statsTeamId, out var providerIds) ? providerIds : [];

    private static IReadOnlyList<TeamIdAlias> Load()
    {
        using var stream = typeof(TeamIdAliases).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The team alias table is not embedded as {ResourceName}.");
        using var document = JsonDocument.Parse(stream);

        var aliases = new List<TeamIdAlias>();
        foreach (var entry in document.RootElement.GetProperty("aliases").EnumerateArray())
        {
            var providerId = Text(entry, "providerId");
            var statsTeamId = Text(entry, "statsTeamId");
            if (providerId.Length == 0 || statsTeamId.Length == 0)
                throw Invalid($"entry for '{providerId}' must name both its providerId and its club's statsTeamId");

            aliases.Add(new TeamIdAlias(providerId, statsTeamId, Text(entry, "name"), Text(entry, "why")));
        }

        // Checked here rather than trusted, for PlayerIdAliases' reason: a second entry for
        // an id would win or lose by file order, and an alias onto an aliased id would make
        // a canonical id that no record names.
        var aliased = new HashSet<string>(StringComparer.Ordinal);
        foreach (var alias in aliases)
        {
            if (!aliased.Add(alias.ProviderId))
                throw Invalid($"'{alias.ProviderId}' is aliased more than once");
        }

        foreach (var alias in aliases)
        {
            if (aliased.Contains(alias.StatsTeamId))
                throw Invalid($"'{alias.ProviderId}' names its club by '{alias.StatsTeamId}', which is itself an alias");
        }

        return aliases;
    }

    private static string Text(JsonElement entry, string property) => Acf.Text(entry, property).Trim();

    private static InvalidOperationException Invalid(string reason) =>
        new($"The team id alias table is invalid: {reason}.");
}

/// <summary>One extra provider team id, and the <c>stats_team_id</c> of the club it belongs to.</summary>
/// <param name="Name">The club's name, for the person reading the table. Never matched on.</param>
/// <param name="Why">Where the id comes from — the phase and the provider season it played under.</param>
public sealed record TeamIdAlias(string ProviderId, string StatsTeamId, string Name, string Why);
