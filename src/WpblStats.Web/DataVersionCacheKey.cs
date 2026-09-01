using Microsoft.AspNetCore.OutputCaching;
using WpblStats.Data;

namespace WpblStats.Web;

/// <summary>
/// The value every cached page is keyed on: the data version the ingestors bump, read once
/// per request ahead of the output cache's lookup.
/// </summary>
/// <remarks>
/// Its own type rather than a lambda in <c>Program.cs</c> because of what it has to do when
/// the read fails. The key is computed in front of the whole pipeline, so an unreachable
/// database or an exhausted connection pool fails <em>here</em> rather than in the page —
/// including on the re-execution of <c>/Error</c>, which is registered ahead of the output
/// cache and therefore runs forward through it. A throw there is rethrown as the original
/// exception and the reader gets a bare empty 500, with no layout and no request id to
/// quote, in exactly the outage the error page exists for (issue #182).
/// <para>
/// Registered as a singleton because it remembers something: see <see cref="ForAsync"/>.
/// </para>
/// </remarks>
public sealed class DataVersionCacheKey
{
    /// <summary>The key's name, as it appears in the output cache's vary-by rules.</summary>
    public const string Name = "data-version";

    /// <summary>
    /// Stands in for a version that has never been read — a host that came up while the
    /// database was already down. It cannot collide with a real version, those being
    /// decimal integers, and nothing is stored under it.
    /// </summary>
    public const string Unavailable = "unavailable";

    /// <summary>
    /// The last version this process read, or null before it has read one. Plain field
    /// reads and writes of a <c>long</c> are atomic, and a race between two requests during
    /// an outage can only pick one of two versions that were both current a moment ago.
    /// </summary>
    private long? _lastRead;

    /// <summary>
    /// The current data version — or, when the database will not answer, the last version
    /// this process read, with storage switched off for this request.
    /// </summary>
    /// <remarks>
    /// Degrading rather than throwing is what lets the request reach a page that can say
    /// something about the failure. Keying on the last version read rather than on a
    /// sentinel is what lets it reach a <em>page</em>: every page already in the cache is
    /// filed under that version, so a reader arriving during an outage is served from the
    /// cache instead of being sent to queries that will fail against the pool that just
    /// refused this one. The version cannot have moved meanwhile — ingest writes to the
    /// same database that is not answering.
    /// <para>
    /// Not storing is the other half. Whatever renders while the database is down is not an
    /// answer to keep for the policy's 24 hours, and it would be filed under the same
    /// last-good version as the healthy pages it would then be indistinguishable from.
    /// </para>
    /// </remarks>
    public async ValueTask<KeyValuePair<string, string>> ForAsync(
        HttpContext httpContext, CancellationToken cancellationToken)
    {
        try
        {
            var db = httpContext.RequestServices.GetRequiredService<WpblDbContext>();
            var version = await DataVersions.CurrentAsync(db, cancellationToken);
            _lastRead = version;
            return new KeyValuePair<string, string>(Name, version.ToString());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A reader who went away is not an outage, which is why cancellation is left
            // to throw: it is the pipeline's own signal and there is nobody to serve.
            httpContext.RequestServices
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger<DataVersionCacheKey>()
                .LogWarning(
                    exception,
                    "Could not read the data version; serving {Path} from the last version read",
                    httpContext.Request.Path);

            DoNotStore(httpContext);
            return new KeyValuePair<string, string>(
                Name, _lastRead?.ToString() ?? Unavailable);
        }
    }

    /// <summary>
    /// Leaves this request able to be served from the cache and unable to be stored in it.
    /// </summary>
    /// <remarks>
    /// Best-effort by construction — the feature is the output-cache middleware's own
    /// handle on the request and is absent if this is ever called outside it. Failing to
    /// switch storage off would cost a stored degraded page and not a failed request, so
    /// there is nothing here worth throwing over.
    /// </remarks>
    private static void DoNotStore(HttpContext httpContext)
    {
        if (httpContext.Features.Get<IOutputCacheFeature>() is { Context: var cache })
            cache.AllowCacheStorage = false;
    }
}
