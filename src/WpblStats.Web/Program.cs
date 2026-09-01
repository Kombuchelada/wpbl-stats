using System.Xml.Linq;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using WpblStats.Data;
using WpblStats.Ingest;
using WpblStats.Web;
using WpblStats.Web.Components;
using WpblStats.Web.Freshness;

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

// Each page states how long it may be reused, computed from the domain state behind it,
// so the edge can cache HTML without anything having to purge it (ADR-0007).
builder.Services.AddScoped<PageFreshnessSource>();

// In production the site sits behind two proxies — Cloudflare's edge and Caddy — and
// sees plain HTTP on the compose network (ADR-0002). Canonical links, Open Graph URLs and
// the sitemap are all built from the request, so without this they would advertise
// http://web:8080 instead of https://wpblstats.com.
//
// The known-proxy list is cleared rather than enumerated: Caddy's address on the compose
// network is assigned by Docker and changes with every recreate. What makes trusting the
// headers safe is that nothing can send them from outside — Caddy overwrites both on
// everything it forwards, and the web container publishes no port at all in production
// (and only a loopback one in the dev stack), so there is no route to it that skips Caddy.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

var app = builder.Build();

// Before anything that reads the scheme or host, which is nearly everything below.
app.UseForwardedHeaders();

// Ahead of everything that answers, so that "does this URL exist" can be asked without
// asking for the page — including ahead of the output cache, which then keys one entry
// per page rather than one per method (issue #98).
app.UseHeadAsGet();

// Routing is named here only so that it lands *after* the rewrite above: left implicit,
// WebApplication puts it at the very front of the pipeline, where it would have already
// chosen the 405-answering endpoint for a HEAD before anything had a chance to say the
// request was really a GET. Everything below this line sat behind routing before too.
app.UseRouting();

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

app.UseSupersededBoxscoreRedirect();

// After the redirect, so a box score the provider abandoned is answered without paying
// for a freshness it will never use; behind the output cache, so a hit doesn't either.
app.UsePageFreshness();

app.MapStaticAssets();
app.MapRazorComponents<App>();

// Every player, team, box score, and leaderboard URL — the SEO asset. Absolute URLs
// use the request host, so the sitemap is correct wherever the site is served from.
app.MapGet("/sitemap.xml", async (HttpContext http, WpblDbContext db, CancellationToken cancellationToken) =>
{
    var baseUri = $"{http.Request.Scheme}://{http.Request.Host}";
    var paths = new List<string> { "/", "/about", "/leaders/batting", "/leaders/pitching" };
    paths.AddRange(await db.Teams.AsNoTracking()
        .Select(t => "/teams/" + t.ProviderId).ToListAsync(cancellationToken));
    paths.AddRange(await db.Players.AsNoTracking()
        .Select(p => "/players/" + p.ProviderId).ToListAsync(cancellationToken));
    // Superseded entries are left out: their box score pages have no content, and every one
    // of them redirects to the game that was actually played, so listing them would spend
    // crawl budget to be told to go somewhere else (issue #21).
    paths.AddRange(await db.Games.AsNoTracking()
        .Where(g => g.SupersededByGameId == null)
        .Select(g => "/games/" + g.ProviderId).ToListAsync(cancellationToken));

    XNamespace ns = "http://www.sitemaps.org/schemas/sitemap/0.9";
    var urlset = new XElement(ns + "urlset",
        paths.Select(path => new XElement(ns + "url", new XElement(ns + "loc", baseUri + path))));
    return Results.Content($"""<?xml version="1.0" encoding="UTF-8"?>{"\n"}{urlset}""", "application/xml");
});

// The origin's own robots.txt (issue #97). Until this existed the path 404'd 20-30 times a day
// and Cloudflare answered it for us with a managed file that was entirely comments: no
// operative line, and no `Sitemap:` — so the sitemap above, which the site goes to some
// trouble to keep honest, was advertised to nothing. Google organic is the site's largest
// referrer, so the crawl path is worth stating rather than inheriting.
//
// Nothing is disallowed: every page here is a reference page and being found is the point.
// The content signals are the position the ticket decided — answer engines may read the
// site, nobody may train on it. They state that position rather than enforce it, being a
// Cloudflare extension no RFC obliges anyone to honour; `Allow:` and `Sitemap:` are the
// operative lines. The tension is recorded on the ticket: the league's own site refuses
// every named AI crawler, and this site is built from that league's feed, so it does not
// extend a training permission its source withheld.
//
// Built from the request like the sitemap, for the same reason: behind two proxies the
// literal host is `web:8080`, and a robots.txt advertising that would be worse than none.
app.MapGet("/robots.txt", (HttpContext http) => Results.Text($"""
    # Reference pages, meant to be found. Search engines and AI answer engines are
    # welcome to read and cite this site; training on it is not permitted.
    User-agent: *
    Content-Signal: search=yes, ai-input=yes, ai-train=no
    Allow: /

    Sitemap: {http.Request.Scheme}://{http.Request.Host}/sitemap.xml

    """, "text/plain"));

// The site described to an answer engine, which robots.txt invites in and sitemap.xml
// hands a URL list without either of them saying what the figures are (issue #185).
app.MapGet("/llms.txt", (HttpContext http) =>
    Results.Text(LlmsTxt.For($"{http.Request.Scheme}://{http.Request.Host}"),
        "text/markdown", System.Text.Encoding.UTF8));

// What the container healthcheck and the uptime monitor ask. Deliberately shallow: it
// reports that this process is up and serving, and nothing about the data behind it. A
// depth check here would tie "restart the container" to "the archive is quiet", and the
// archive being quiet at 4am is normal.
//
// HEAD is mapped alongside GET because MapGet does not imply it, and the uptime monitor
// asks with HEAD first: without this it took a 405 and retried, doubling every check and
// parking a permanent 405 in the zone's error breakdown (issue #59). The site now rewrites
// HEAD to GET ahead of routing (issue #98), so nothing reaches this list as a HEAD any more
// and it is unreachable belt-and-braces: kept so that the probe the restart decision hangs
// on keeps working on its own terms if the rewrite is ever moved or removed.
app.MapMethods("/health", ["GET", "HEAD"], () => Results.Text("ok")).ShortCircuit();

app.Run();

// Exposes the entry point to WebApplicationFactory in the seam-1 test harness.
public partial class Program;
