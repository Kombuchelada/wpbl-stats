using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

public sealed class WpblDbContext(DbContextOptions<WpblDbContext> options) : DbContext(options)
{
    public DbSet<Season> Seasons => Set<Season>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<Game> Games => Set<Game>();
    public DbSet<Player> Players => Set<Player>();
    public DbSet<Linescore> Linescores => Set<Linescore>();
    public DbSet<BattingLine> BattingLines => Set<BattingLine>();
    public DbSet<PitchingLine> PitchingLines => Set<PitchingLine>();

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
            game.HasOne(g => g.Season).WithMany().HasForeignKey(g => g.SeasonId);
            game.HasOne(g => g.HomeTeam).WithMany().HasForeignKey(g => g.HomeTeamId)
                .OnDelete(DeleteBehavior.Restrict);
            game.HasOne(g => g.AwayTeam).WithMany().HasForeignKey(g => g.AwayTeamId)
                .OnDelete(DeleteBehavior.Restrict);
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
    }
}
