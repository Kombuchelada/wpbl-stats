using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Domain;

namespace WpblStats.Data;

public sealed class WpblDbContext(DbContextOptions<WpblDbContext> options) : DbContext(options)
{
    public DbSet<Season> Seasons => Set<Season>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<Game> Games => Set<Game>();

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
    }
}
