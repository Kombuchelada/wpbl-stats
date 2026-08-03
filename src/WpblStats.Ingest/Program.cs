using Microsoft.EntityFrameworkCore;
using WpblStats.Data;
using WpblStats.Ingest;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddDbContext<WpblDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("wpbl")));
builder.Services.AddHostedService<ArchiveIngestWorker>();

var host = builder.Build();
host.Run();
