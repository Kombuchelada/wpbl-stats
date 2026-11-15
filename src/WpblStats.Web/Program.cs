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
// single-row read — far cheaper than re-rendering a page's queries. It is also the first
// database read of every request, which is why the key has a type of its own to say what
// happens when it fails: see DataVersionCacheKey.
builder.Services.AddSingleton<DataVersionCacheKey>();
builder.Services.AddOutputCache(options =>
{
    options.AddBasePolicy(policy => policy
        .Expire(TimeSpan.FromHours(24))
        .VaryByValue((httpContext, cancellationToken) => httpContext.RequestServices
            .GetRequiredService<DataVersionCacheKey>()
            .ForAsync(httpContext, cancellationToken)));
});

// Each page states how long it may be reused, computed from the domain state behind it,
// so the edge can cache HTML without anything having to purge it (ADR-0007).
builder.Services.AddScoped<PageFreshnessSource>();

// The same question asked of every page at once, once a night, for the record that says
// what a wider TTL would have served stale (#119). Answered on the admin listener below.
builder.Services.AddScoped<FreshnessSnapshot>();

// Which port the admin listener is, if this deployment binds one. Unset means no admin
// endpoint answers anywhere — the direction to fail in, since the alternative is one
// answering on the site.
var adminPort = builder.Configuration.GetValue<int?>("Admin:Port");

// In production the site sits behind two proxies — Cloudflare's edge and Caddy — and
// sees plain HTTP on the compose network (ADR-0002). Canonical links, Open Graph URLs and
// the sitemap are all built from the request, so without this they would advertise
// http://web:8080 instead of https://wpblstats.com.
//
// The known-proxy list is cleared rather than enumerated: Caddy's address on the compose
// network is assigned by Docker and changes with every recreate. What makes trusting the
// headers safe is that nothing can send them from outside — Caddy overwrites both on
// everything it forwards, and the container never publishes the *site's* port, in either
// stack, so there is no route to the site that skips Caddy.
//
// The admin listener below is published, on loopback and nowhere else (#119), so a caller
// already on the droplet can forge these headers where before it could not. That is stated
// where the port is opened, in deploy/docker-compose.prod.yml: the blast radius is a
// response only that local caller sees, since every URL this site emits is built per
// request, and the set of local callers is root and `deploy`.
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
app.UsePlayerAliasRedirect();

// After the redirects, so a box score the provider abandoned, or a player's alias id, is
// answered without paying for a freshness it will never use; behind the output cache, so
// a hit doesn't either.
app.UsePageFreshness();

app.MapStaticAssets();
app.MapRazorComponents<App>();

// Every player, team, box score, and leaderboard URL — the SEO asset — each with the
// date the provider last said its subject changed (issue #177). Built in Sitemap.
app.MapGet("/sitemap.xml", async (HttpContext http, WpblDbContext db, CancellationToken cancellationToken) =>
{
    // The path list lives in SitePaths, shared with the nightly freshness snapshot (#119).
    // What belongs in a sitemap and what belongs in that record are the same set — every
    // page with a URL — and keeping two enumerations means the day one grows a page type
    // the other stops covering it, silently at the snapshot's end. Sitemap adds the
    // `lastmod` each of those paths carries (issue #177).
    var urlset = await Sitemap.BuildAsync(
        $"{http.Request.Scheme}://{http.Request.Host}", db, cancellationToken);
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

// Which page is on which freshness tier, as newline-delimited JSON, for the nightly record
// scripts/edge-analytics-pull.sh stores beside the readership series (#119, #115).
//
// ON THE ADMIN LISTENER, NOT THE SITE, and both halves of that are load-bearing. This is
// the site's own caching scheme: served on the site it would be visible to Cloudflare and
// to every reader, which is also why the tier is not a response header — one kept header
// would mean deleting deploy/Caddyfile's `resp_headers delete` and curating the rest by
// hand, turning a self-maintaining blocklist into one that rots. And a listener no site
// block covers is out of the access log by construction rather than by a filter.
//
// A snapshot per night, not a tier per request: the same join at a thousand times the
// volume, whose extra resolution is a tier change landing at 3pm rather than at midnight —
// below the granularity of any TTL decision anyone would make from it (#119).
//
// The 404 for everything else is the whole gate. `adminPort` is null unless a deployment
// binds one, so a stack that never heard of this endpoint does not serve it.
app.MapGet(AdminListener.PageFreshnessPath,
    async (HttpContext http, FreshnessSnapshot snapshot, CancellationToken cancellationToken) =>
        AdminListener.Receives(http, adminPort)
            ? Results.Text(
                await snapshot.NdjsonAsync(
                    DateOnly.FromDateTime(DateTime.UtcNow), cancellationToken),
                "application/x-ndjson")
            : Results.NotFound())
    // The base output-cache policy covers every request through the middleware, and a
    // cached snapshot is a lie about the moment it claims to describe: the pull job asks
    // once a night and would be handed whatever the last caller saw.
    .CacheOutput(policy => policy.NoCache());

app.Run();

// Exposes the entry point to WebApplicationFactory in the seam-1 test harness.
public partial class Program;
