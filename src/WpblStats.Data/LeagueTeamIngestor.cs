using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WpblStats.Core.Curation;
using WpblStats.Core.League;

namespace WpblStats.Data;

/// <summary>
/// Applies the league's team records to the teams the stats feed already knows about,
/// joined on <c>stats_team_id</c> → <c>Team.CanonicalProviderId</c>, so a record reaches
/// every row of its club, its postseason ids included. Update-only and biography-only,
/// exactly like <see cref="PlayerDirectoryIngestor"/>: a record that matches nothing is
/// counted, never minted.
/// </summary>
/// <remarks>
/// The join key is what this collection is really for. Every team record publishes a
/// Presto team id, which turns a league game record's <c>away_team</c> post id into a team
/// we hold — and that is what makes matching a game on its date exact rather than
/// approximate (issue #76).
/// </remarks>
public sealed class LeagueTeamIngestor(WpblDbContext db, ILogger<LeagueTeamIngestor>? logger = null)
{
    /// <returns>How many known teams the payload updated, and how many records matched none.</returns>
    public async Task<(int Matched, int Unmatched)> IngestAsync(
        LeagueTeamPayload payload, CancellationToken cancellationToken = default)
    {
        // Provider team ids are season-scoped (they key per season in the schema), but the
        // league's records name a club rather than a club-in-a-season — so a record
        // decorates that club in every season it has played.
        var teams = await db.Teams.ToListAsync(cancellationToken);

        // Counted in records, not in rows: a club that has played two seasons is two rows
        // and one record, and a tuple whose halves are in different units is a log line
        // nobody can read.
        var matched = 0;
        foreach (var record in payload.Teams)
        {
            if (record.StatsTeamId.Length == 0)
                continue;

            // The club's alias rows too: the record names only its regular-season id, and
            // a postseason box score is as much the club's as any other (caveat 55). The
            // LeaguePostId this hands an alias row also lets LeagueGameIngestor.Match pair a
            // postseason wp/games record that lacks a stats_game_id by date — still only
            // when exactly one game fits.
            var club = TeamIdAliases.CanonicalOf(record.StatsTeamId);
            var rows = teams.Where(t => t.CanonicalProviderId == club).ToList();
            if (rows.Count == 0)
                continue;

            matched++;
            foreach (var team in rows)
            {
                team.LeaguePostId = record.PostId;
                team.Abbreviation = record.Abbreviation;
                team.PrimaryColor = record.PrimaryColor;
                team.SecondaryColor = record.SecondaryColor;
                team.LogoUrl = record.LogoUrl;
                team.LeagueProfileUrl = record.ProfileUrl;
            }
        }

        var unmatched = payload.Teams.Count - matched;
        if (unmatched > 0)
            logger?.LogInformation(
                "League teams: {Unmatched} record(s) name a team no game has produced yet; skipped",
                unmatched);

        await DataVersions.BumpIfChangedAsync(db, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return (matched, unmatched);
    }
}
