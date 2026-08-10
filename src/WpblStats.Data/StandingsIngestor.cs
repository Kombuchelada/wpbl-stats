using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;
using WpblStats.Core.Presto;

namespace WpblStats.Data;

/// <summary>
/// Upserts a standings snapshot — the league's own table — onto the season's teams.
/// Idempotent, and a snapshot that reaches less far into the season than what is already
/// stored (per the payload's <c>source_through</c>) never regresses it.
/// </summary>
/// <remarks>
/// A snapshot is the whole table, not a set of edits to it, so a team missing from a
/// newer one loses its row rather than keeping a line nothing published. Four teams have
/// never changed, but a standings table that silently keeps a stale row is exactly the
/// failure this site exists to not have.
/// </remarks>
public sealed class StandingsIngestor(WpblDbContext db)
{
    /// <param name="snapshotKey">
    /// The Archive key the payload was read from, stamped onto every row it writes, for
    /// the same reason the games index stamps games: a row must trace back to the
    /// captured response it came from.
    /// </param>
    /// <returns>Teams written, or zero if the snapshot was older than what is stored.</returns>
    public async Task<int> IngestAsync(
        StandingsPayload payload, string snapshotKey, CancellationToken cancellationToken = default)
    {
        var season = await db.Seasons.SingleOrDefaultAsync(s => s.ProviderId == payload.SeasonId, cancellationToken)
            // Not created here: a season exists because games were played in it, and the
            // games index is what says so. Throwing leaves the snapshot unmarked, so it
            // is retried next poll — the same self-healing an early boxscore relies on.
            ?? throw new InvalidOperationException(
                $"Standings snapshot names season '{payload.SeasonId}', which no games index has created yet.");

        var teams = await db.Teams
            .Where(t => t.SeasonId == season.Id)
            .ToDictionaryAsync(t => t.ProviderId, cancellationToken);
        var rows = await db.StandingsRows
            .Where(r => r.SeasonId == season.Id)
            .ToDictionaryAsync(r => r.TeamId, cancellationToken);

        // Snapshots can be ingested out of capture order (late-arriving files, restarts);
        // the provider's own clock decides which table is the newest one seen. Compared
        // across the table rather than row by row, because a table is ingested whole.
        var stored = rows.Values.Select(r => r.SourceThrough).DefaultIfEmpty(null).Max();
        if (payload.SourceThrough < stored)
            return 0;

        foreach (var entry in payload.Teams)
        {
            if (!teams.TryGetValue(entry.TeamId, out var team))
                throw new InvalidOperationException(
                    $"Standings snapshot names team '{entry.TeamId}', which no games index has created yet.");

            if (!rows.Remove(team.Id, out var row))
            {
                row = new StandingsRow { SeasonId = season.Id, TeamId = team.Id };
                db.StandingsRows.Add(row);
            }

            row.Position = entry.Position;
            row.Rank = entry.Rank;
            row.Tied = entry.Tied;
            row.Wins = entry.Wins;
            row.Losses = entry.Losses;
            row.Ties = entry.Ties;
            row.WinningPercentage = entry.WinningPercentage;
            row.GamesBehind = entry.GamesBehind;
            row.RunDifferential = entry.RunDifferential;
            row.SourceThrough = payload.SourceThrough ?? row.SourceThrough;
            row.SnapshotKey = snapshotKey;
        }

        // Whatever the snapshot did not list is no longer in the league's table.
        db.StandingsRows.RemoveRange(rows.Values);

        await DataVersions.BumpIfChangedAsync(db, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return payload.Teams.Count;
    }
}
