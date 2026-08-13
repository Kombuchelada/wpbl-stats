using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

public static class DataVersions
{
    // Keyed on EF's own property metadata, which the model holds one instance of for the
    // life of the process — so the attribute lookup happens once per column ever, not once
    // per row per poll.
    private static readonly ConcurrentDictionary<IProperty, bool> IsProvenance = new();

    /// <summary>
    /// Bumps the data version iff the change tracker holds pending changes a reader would
    /// see — call after staging upserts, before SaveChanges. A no-change ingest leaves the
    /// version (and therefore every cached page) untouched.
    /// </summary>
    public static async Task BumpIfChangedAsync(WpblDbContext db, CancellationToken cancellationToken)
    {
        if (!HasReaderVisibleChanges(db))
            return;

        var version = await db.DataVersions.SingleOrDefaultAsync(cancellationToken);
        if (version is null)
        {
            version = new DataVersion { Id = 1 };
            db.DataVersions.Add(version);
        }

        version.Value++;
    }

    public static Task<long> CurrentAsync(WpblDbContext db, CancellationToken cancellationToken) =>
        db.DataVersions.AsNoTracking().Select(v => v.Value).SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Whether the staged changes would change what a page says. Provenance is the whole
    /// difference from <c>ChangeTracker.HasChanges()</c>: capture writes a snapshot every
    /// poll and ingest stamps its key on every row it touches, so on a quiet league the
    /// tracker is never empty and the version used to advance once a minute forever —
    /// flushing the output cache with it (issue #94, ADR-0007). The keys are still
    /// written; they just don't count as news.
    /// </summary>
    private static bool HasReaderVisibleChanges(WpblDbContext db)
    {
        foreach (var entry in db.ChangeTracker.Entries())
        {
            switch (entry.State)
            {
                // A row arriving or leaving is visible whatever its columns hold; there is
                // no such thing as a provenance-only row.
                case EntityState.Added:
                case EntityState.Deleted:
                    return true;

                case EntityState.Modified when entry.Properties.Any(IsReaderVisibleEdit):
                    return true;
            }
        }

        return false;
    }

    private static bool IsReaderVisibleEdit(PropertyEntry property) =>
        property.IsModified &&
        !IsProvenance.GetOrAdd(
            property.Metadata,
            p => p.PropertyInfo?.GetCustomAttribute<ProvenanceAttribute>() is not null);
}
