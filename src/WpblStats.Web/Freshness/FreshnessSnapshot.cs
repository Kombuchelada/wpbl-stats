using System.Text;
using System.Text.Json;
using WpblStats.Data;

namespace WpblStats.Web.Freshness;

/// <summary>
/// Which page is on which freshness tier, right now, for every page the site has — the
/// record #119 takes once a night so that #120 can ask, after the fact, what a wider TTL
/// would have served stale.
/// </summary>
/// <remarks>
/// It has a clock on it. <c>Game.Settled</c> is computed from the row as it stands and
/// nothing keeps a transition history, so a tier that was true last Tuesday cannot be
/// recovered later by any amount of querying: a night this is not taken is a night that
/// stays empty. That is why the pull job treats a missing snapshot as a failure rather
/// than as something tomorrow will fill in (scripts/edge-analytics-pull.sh).
/// </remarks>
public sealed class FreshnessSnapshot(WpblDbContext db, PageFreshnessSource freshness)
{
    /// <summary>Serialised the way the store reads it back: camelCase keys, one per line.</summary>
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Every path's tier, in path order, each row stamped with <paramref name="day"/>.
    /// </summary>
    /// <remarks>
    /// One <see cref="PageFreshnessSource.ForAsync"/> per path, sequentially, which is a few
    /// hundred small queries against a table of a few dozen games. That is the honest cost
    /// of asking the same question the site asks per request, and it is paid once a night
    /// on the admin listener rather than on anything a reader waits for.
    /// </remarks>
    public async Task<IReadOnlyList<FreshnessSnapshotRow>> RowsAsync(
        DateOnly day, CancellationToken cancellationToken)
    {
        var date = day.ToString("yyyy-MM-dd");
        var rows = new List<FreshnessSnapshotRow>();

        foreach (var path in (await SitePaths.AllAsync(db, cancellationToken)).Order(StringComparer.Ordinal))
        {
            var tier = await freshness.ForAsync(path, cancellationToken);

            // A page the site lists but declares no freshness for should not exist, and if
            // it ever does the row still goes in saying so. Dropping it would leave a
            // snapshot that is short by a page with nothing to say which one, and this
            // record's whole value is that a page's absence from it means something.
            rows.Add(new FreshnessSnapshotRow(date, path, tier?.Tier.ToString() ?? "none"));
        }

        return rows;
    }

    /// <summary>
    /// The snapshot as the body of a response: newline-delimited JSON, trailing newline
    /// included, stored verbatim by the puller and read by DuckDB with
    /// <c>format='newline_delimited'</c>.
    /// </summary>
    public async Task<string> NdjsonAsync(DateOnly day, CancellationToken cancellationToken)
    {
        var body = new StringBuilder();
        foreach (var row in await RowsAsync(day, cancellationToken))
            body.Append(JsonSerializer.Serialize(row, Json)).Append('\n');

        return body.ToString();
    }
}

/// <param name="Date">
/// The UTC day the snapshot was taken. Written by the site rather than assumed by the
/// puller, so a run either side of midnight UTC files the day it actually measured — and
/// so the row joins against the readership series, which is keyed the same way.
/// </param>
/// <param name="Tier">
/// The <see cref="FreshnessTier"/> name, or <c>none</c> for a listed page the site declares
/// no freshness for.
/// </param>
public sealed record FreshnessSnapshotRow(string Date, string Path, string Tier);
