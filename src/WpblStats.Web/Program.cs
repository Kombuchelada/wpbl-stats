using Microsoft.EntityFrameworkCore;
using WpblStats.Data;
using WpblStats.Web.Components;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents();
builder.Services.AddDbContext<WpblDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("wpbl")));

// Rendered pages are cached until an ingest changes data: the cache key varies on the
// data version the ingestors bump, so a data-changing cycle invalidates every page at
// once while a no-change cycle leaves the cache warm. Checking the version is one
// single-row read — far cheaper than re-rendering a page's queries.
builder.Services.AddOutputCache(options =>
{
    options.AddBasePolicy(policy => policy
        .Expire(TimeSpan.FromHours(24))
        .VaryByValue(async (httpContext, cancellationToken) =>
        {
            var db = httpContext.RequestServices.GetRequiredService<WpblDbContext>();
            var version = await DataVersions.CurrentAsync(db, cancellationToken);
            return new KeyValuePair<string, string>("data-version", version.ToString());
        }));
});

var app = builder.Build();

await WpblDatabase.MigrateAsync(app.Services);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();
app.UseOutputCache();

app.MapStaticAssets();
app.MapRazorComponents<App>();

app.Run();

// Exposes the entry point to WebApplicationFactory in the seam-1 test harness.
public partial class Program;
