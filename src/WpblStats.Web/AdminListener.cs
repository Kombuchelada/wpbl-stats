namespace WpblStats.Web;

/// <summary>
/// The second socket the web process listens on, and what may be asked of it. Nothing here
/// is part of the site: Caddy proxies <c>web:8080</c> and only that, so a request can only
/// arrive on this port from inside the box (deploy/docker-compose.prod.yml publishes it on
/// the droplet's loopback for scripts/edge-analytics-pull.sh, over SSH as <c>deploy</c>).
/// </summary>
/// <remarks>
/// A port rather than a path prefix on the site, and the difference is the whole point of
/// issue #119. What it answers is which page is on which freshness tier, which is the
/// site's own caching scheme; served on the site it would be readable by Cloudflare, by
/// every reader, and by anyone curious how this site decides what is settled. It is also
/// how the record stays out of the access log by construction rather than by a filter —
/// deploy/Caddyfile's log directive is imported into site blocks only, and no site block
/// proxies this port.
/// <para>
/// The gate is the local port a request arrived on, so a deployment that never binds
/// <see cref="DefaultPort"/> simply has no admin endpoints — the safe direction. The
/// converse is the thing to watch: bind this port as the *site's* and Caddy would happily
/// publish everything below. <c>ASPNETCORE_URLS</c> lists both, site first, in both stack
/// files, and the tests in DeploymentPolicyTests hold them to it.
/// </para>
/// </remarks>
public static class AdminListener
{
    /// <summary>
    /// The port the admin listener binds when a deployment binds one at all. Configurable
    /// as <c>Admin:Port</c> for a machine where 8081 is taken; the two stack files and the
    /// pull script all use this.
    /// </summary>
    public const int DefaultPort = 8081;

    /// <summary>
    /// Tonight's <c>path -&gt; tier</c> record (issue #119), as newline-delimited JSON —
    /// one row per page, <c>{date, path, tier}</c>, which is the shape
    /// <c>$WPBL_DATA_ROOT/backups/wpbl-edge</c> stores and DuckDB globs (deploy/ANALYTICS.md).
    /// </summary>
    public const string PageFreshnessPath = "/internal/page-freshness";

    /// <summary>Whether this request arrived on the admin listener rather than the site.</summary>
    public static bool Receives(HttpContext http, int? adminPort) =>
        adminPort is int port && http.Connection.LocalPort == port;
}
