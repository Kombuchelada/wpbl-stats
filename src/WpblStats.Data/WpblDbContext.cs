using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

public sealed class WpblDbContext(DbContextOptions<WpblDbContext> options) : DbContext(options)
{
    public DbSet<Season> Seasons => Set<Season>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<Game> Games => Set<Game>();
    public DbSet<Venue> Venues => Set<Venue>();
    public DbSet<Player> Players => Set<Player>();
    public DbSet<Linescore> Linescores => Set<Linescore>();
    public DbSet<BattingLine> BattingLines => Set<BattingLine>();
    public DbSet<PitchingLine> PitchingLines => Set<PitchingLine>();
    public DbSet<FieldingLine> FieldingLines => Set<FieldingLine>();
    public DbSet<Play> Plays => Set<Play>();
    public DbSet<Pitch> Pitches => Set<Pitch>();
    public DbSet<TrackingActivity> TrackingActivities => Set<TrackingActivity>();
    public DbSet<DerivedBattingLine> DerivedBattingLines => Set<DerivedBattingLine>();
    public DbSet<DerivedPitchingLine> DerivedPitchingLines => Set<DerivedPitchingLine>();
    public DbSet<PublishedBattingLine> PublishedBattingLines => Set<PublishedBattingLine>();
    public DbSet<PublishedPitchingLine> PublishedPitchingLines => Set<PublishedPitchingLine>();
    public DbSet<SeasonBattingLine> SeasonBattingLines => Set<SeasonBattingLine>();
    public DbSet<SeasonPitchingLine> SeasonPitchingLines => Set<SeasonPitchingLine>();
    public DbSet<SeasonFieldingLine> SeasonFieldingLines => Set<SeasonFieldingLine>();
    public DbSet<StandingsRow> StandingsRows => Set<StandingsRow>();
    public DbSet<DataVersion> DataVersions => Set<DataVersion>();
    public DbSet<LeagueGameJoin> LeagueGameJoins => Set<LeagueGameJoin>();
    public DbSet<IngestedSnapshot> IngestedSnapshots => Set<IngestedSnapshot>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Season>(season =>
        {
            season.HasIndex(s => s.ProviderId).IsUnique();
        });

        modelBuilder.Entity<Team>(team =>
        {
            // Provider team ids are season-scoped; the league will grow seasons.
            team.HasIndex(t => new { t.SeasonId, t.ProviderId }).IsUnique();
            team.HasOne(t => t.Season).WithMany().HasForeignKey(t => t.SeasonId);
        });

        modelBuilder.Entity<Game>(game =>
        {
            game.HasIndex(g => g.ProviderId).IsUnique();
            // As strings, like every other enum stored here: a phase is about to be part of
            // the key three season-line tables are grouped on (#213), and a number in that
            // column would make every ad-hoc query about a total unreadable.
            game.Property(g => g.Phase).HasConversion<string>();
            game.Property(g => g.Round).HasConversion<string>();
            game.HasOne(g => g.Season).WithMany().HasForeignKey(g => g.SeasonId);
            game.HasOne(g => g.HomeTeam).WithMany().HasForeignKey(g => g.HomeTeamId)
                .OnDelete(DeleteBehavior.Restrict);
            game.HasOne(g => g.AwayTeam).WithMany().HasForeignKey(g => g.AwayTeamId)
                .OnDelete(DeleteBehavior.Restrict);
            game.HasOne(g => g.LeagueVenue).WithMany().HasForeignKey(g => g.LeagueVenueId)
                .OnDelete(DeleteBehavior.Restrict);
            // Self-referencing: the game that replaced an entry the provider abandoned. Kept
            // rather than deleted (ADR-0006), so nothing here ever cascades.
            game.HasOne(g => g.SupersededBy).WithMany().HasForeignKey(g => g.SupersededByGameId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Venue>(venue =>
        {
            // The league's WordPress post id, which is what a game record names.
            venue.HasIndex(v => v.LeaguePostId).IsUnique();
        });

        modelBuilder.Entity<Player>(player =>
        {
            player.HasIndex(p => p.ProviderId).IsUnique();
        });

        modelBuilder.Entity<Linescore>(linescore =>
        {
            linescore.HasIndex(l => new { l.GameId, l.TeamId }).IsUnique();
            linescore.HasOne(l => l.Game).WithMany().HasForeignKey(l => l.GameId);
            linescore.HasOne(l => l.Team).WithMany().HasForeignKey(l => l.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<BattingLine>(line =>
        {
            line.HasIndex(l => new { l.GameId, l.PlayerId }).IsUnique();
            line.HasOne(l => l.Game).WithMany().HasForeignKey(l => l.GameId);
            line.HasOne(l => l.Team).WithMany().HasForeignKey(l => l.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
            line.HasOne(l => l.Player).WithMany().HasForeignKey(l => l.PlayerId);
        });

        modelBuilder.Entity<PitchingLine>(line =>
        {
            line.HasIndex(l => new { l.GameId, l.PlayerId }).IsUnique();
            line.HasOne(l => l.Game).WithMany().HasForeignKey(l => l.GameId);
            line.HasOne(l => l.Team).WithMany().HasForeignKey(l => l.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
            line.HasOne(l => l.Player).WithMany().HasForeignKey(l => l.PlayerId);
        });

        modelBuilder.Entity<FieldingLine>(line =>
        {
            line.HasIndex(l => new { l.GameId, l.PlayerId }).IsUnique();
            line.HasOne(l => l.Game).WithMany().HasForeignKey(l => l.GameId);
            line.HasOne(l => l.Team).WithMany().HasForeignKey(l => l.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
            line.HasOne(l => l.Player).WithMany().HasForeignKey(l => l.PlayerId);
        });

        modelBuilder.Entity<Play>(play =>
        {
            play.HasIndex(p => new { p.GameId, p.Sequence }).IsUnique();
            play.HasOne(p => p.Game).WithMany().HasForeignKey(p => p.GameId);
            play.HasOne(p => p.Team).WithMany().HasForeignKey(p => p.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
            play.Property(p => p.Half).HasConversion<string>();
        });

        modelBuilder.Entity<DerivedBattingLine>(line =>
        {
            line.HasIndex(l => new { l.GameId, l.PlayerId }).IsUnique();
            line.HasOne(l => l.Game).WithMany().HasForeignKey(l => l.GameId);
            line.HasOne(l => l.Team).WithMany().HasForeignKey(l => l.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
            line.HasOne(l => l.Player).WithMany().HasForeignKey(l => l.PlayerId);
        });

        modelBuilder.Entity<DerivedPitchingLine>(line =>
        {
            line.HasIndex(l => new { l.GameId, l.PlayerId }).IsUnique();
            line.HasOne(l => l.Game).WithMany().HasForeignKey(l => l.GameId);
            line.HasOne(l => l.Team).WithMany().HasForeignKey(l => l.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
            line.HasOne(l => l.Player).WithMany().HasForeignKey(l => l.PlayerId);
        });

        modelBuilder.Entity<PublishedBattingLine>(line =>
        {
            line.HasIndex(l => new { l.GameId, l.PlayerId }).IsUnique();
            line.HasOne(l => l.Game).WithMany().HasForeignKey(l => l.GameId);
            line.HasOne(l => l.Team).WithMany().HasForeignKey(l => l.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
            line.HasOne(l => l.Player).WithMany().HasForeignKey(l => l.PlayerId);
            // As a string, like every other enum stored here: which record a figure came
            // from is the thing this table exists to say, and a reader at the psql prompt
            // should not have to look up what 1 means.
            line.Property(l => l.Source).HasConversion<string>();
        });

        modelBuilder.Entity<PublishedPitchingLine>(line =>
        {
            line.HasIndex(l => new { l.GameId, l.PlayerId }).IsUnique();
            line.HasOne(l => l.Game).WithMany().HasForeignKey(l => l.GameId);
            line.HasOne(l => l.Team).WithMany().HasForeignKey(l => l.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
            line.HasOne(l => l.Player).WithMany().HasForeignKey(l => l.PlayerId);
            line.Property(l => l.Source).HasConversion<string>();
        });

        modelBuilder.Entity<SeasonBattingLine>(line =>
        {
            // Phase is in the key, not a filter each read site is trusted to remember
            // (ADR-0012, issue #213): a total that spanned two phases is now a row that
            // cannot be written rather than a number nobody notices. Stored as a string
            // like every other enum here, for the reason PublishedBattingLine.Source
            // gives — a reader at the psql prompt should not have to look up what 1 means.
            line.HasIndex(l => new { l.SeasonId, l.Phase, l.PlayerId }).IsUnique();
            line.Property(l => l.Phase).HasConversion<string>();
            line.HasOne(l => l.Season).WithMany().HasForeignKey(l => l.SeasonId);
            line.HasOne(l => l.Team).WithMany().HasForeignKey(l => l.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
            line.HasOne(l => l.Player).WithMany().HasForeignKey(l => l.PlayerId);
        });

        modelBuilder.Entity<SeasonPitchingLine>(line =>
        {
            // Phase in the key, for the batting line's reason above.
            line.HasIndex(l => new { l.SeasonId, l.Phase, l.PlayerId }).IsUnique();
            line.Property(l => l.Phase).HasConversion<string>();
            line.HasOne(l => l.Season).WithMany().HasForeignKey(l => l.SeasonId);
            line.HasOne(l => l.Team).WithMany().HasForeignKey(l => l.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
            line.HasOne(l => l.Player).WithMany().HasForeignKey(l => l.PlayerId);
        });

        modelBuilder.Entity<SeasonFieldingLine>(line =>
        {
            // Phase in the key, for the batting line's reason above.
            line.HasIndex(l => new { l.SeasonId, l.Phase, l.PlayerId }).IsUnique();
            line.Property(l => l.Phase).HasConversion<string>();
            line.HasOne(l => l.Season).WithMany().HasForeignKey(l => l.SeasonId);
            line.HasOne(l => l.Team).WithMany().HasForeignKey(l => l.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
            line.HasOne(l => l.Player).WithMany().HasForeignKey(l => l.PlayerId);
        });

        modelBuilder.Entity<StandingsRow>(row =>
        {
            row.HasIndex(r => new { r.SeasonId, r.TeamId }).IsUnique();
            row.HasOne(r => r.Season).WithMany().HasForeignKey(r => r.SeasonId);
            row.HasOne(r => r.Team).WithMany().HasForeignKey(r => r.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<IngestedSnapshot>(snapshot =>
        {
            snapshot.HasIndex(s => s.Path).IsUnique();
        });

        modelBuilder.Entity<Pitch>(pitch =>
        {
            pitch.HasIndex(p => new { p.PlayId, p.Sequence }).IsUnique();
            pitch.HasOne(p => p.Play).WithMany(p => p.Pitches).HasForeignKey(p => p.PlayId);
        });

        modelBuilder.Entity<TrackingActivity>(activity =>
        {
            activity.HasIndex(a => new { a.GameId, a.ActivityId }).IsUnique();
            activity.HasOne(a => a.Game).WithMany().HasForeignKey(a => a.GameId);
            activity.Property(a => a.Half).HasConversion<string>();
        });
    }
}
