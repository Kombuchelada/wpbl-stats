using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using WpblStats.Data;
using WpblStats.Ingest;
using WpblStats.Web.Components;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents();
builder.Services.AddDbContext<WpblDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("wpbl")));

// The site ingests the Archive itself: one deployable, one process, and the job runs
// where its only consumer already is (ADR-0003). It cannot take the host down with it.
builder.Services.AddArchiveIngest();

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

// Every player, team, box score, and leaderboard URL — the SEO asset. Absolute URLs
// use the request host, so the sitemap is correct wherever the site is served from.
app.MapGet("/sitemap.xml", async (HttpContext http, WpblDbContext db, CancellationToken cancellationToken) =>
{
    var baseUri = $"{http.Request.Scheme}://{http.Request.Host}";
    var paths = new List<string> { "/", "/leaders/batting", "/leaders/pitching" };
    paths.AddRange(await db.Teams.AsNoTracking()
        .Select(t => "/teams/" + t.ProviderId).ToListAsync(cancellationToken));
    paths.AddRange(await db.Players.AsNoTracking()
        .Select(p => "/players/" + p.ProviderId).ToListAsync(cancellationToken));
    paths.AddRange(await db.Games.AsNoTracking()
        .Select(g => "/games/" + g.ProviderId).ToListAsync(cancellationToken));

    XNamespace ns = "http://www.sitemaps.org/schemas/sitemap/0.9";
    var urlset = new XElement(ns + "urlset",
        paths.Select(path => new XElement(ns + "url", new XElement(ns + "loc", baseUri + path))));
    return Results.Content($"""<?xml version="1.0" encoding="UTF-8"?>{"\n"}{urlset}""", "application/xml");
});

app.Run();

// Exposes the entry point to WebApplicationFactory in the seam-1 test harness.
public partial class Program;
