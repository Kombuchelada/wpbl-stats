using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

public static class DataVersions
{
    /// <summary>
    /// Bumps the data version iff the change tracker holds pending changes — call after
    /// staging upserts, before SaveChanges. A no-change ingest leaves the version (and
    /// therefore every cached page) untouched.
    /// </summary>
    public static async Task BumpIfChangedAsync(WpblDbContext db, CancellationToken cancellationToken)
    {
        if (!db.ChangeTracker.HasChanges())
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
}
