using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace WpblStats.Data;

/// <summary>Lets `dotnet ef migrations add` run against this project without a startup app.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<WpblDbContext>
{
    public WpblDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<WpblDbContext>()
            .UseNpgsql("Host=localhost;Database=wpbl_design")
            .Options);
}
