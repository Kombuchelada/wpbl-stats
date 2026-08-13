namespace WpblStats.Web.Freshness;

/// <summary>
/// Emits the <c>Cache-Control</c> a page declares for itself — the one place that writes it
/// (ADR-0007).
/// </summary>
public static class PageFreshnessHeader
{
    /// <summary>
    /// Puts each page's own freshness on its response, and leaves everything else without a
    /// <c>Cache-Control</c> at all.
    /// </summary>
    /// <remarks>
    /// Middleware rather than something each page does, for the reason the type exists: one
    /// writer that cannot be forgotten. It is registered behind the output cache, so a cache
    /// hit never pays for the lookup and replays the header stored with the response —
    /// which is why ADR-0007 ships at 60 seconds uniform, effective staleness being the
    /// stored entry's age plus this window once Caddy strips <c>Age</c>.
    /// <para>
    /// The header is written on the way *in*, before the page renders. Waiting until the
    /// response starts would be too late to be stored: the output cache captures the
    /// response as the pipeline below finishes, and a response-starting callback runs after
    /// that — so the header would reach the first reader of a page and nobody served the
    /// entry afterwards, which is nearly everybody.
    /// </para>
    /// <para>
    /// A page that turns out not to be one takes it back off again. Only a <c>200</c> keeps
    /// a freshness — a 404 a component reaches by calling <c>NavigationManager.NotFound</c>
    /// does so after this has run, and a mistyped id cached at the edge would answer a real
    /// one for the same URL later.
    /// </para>
    /// </remarks>
    public static void UsePageFreshness(this WebApplication app) =>
        app.Use(async (context, next) =>
        {
            var source = context.RequestServices.GetRequiredService<PageFreshnessSource>();
            var freshness = await source.ForAsync(context.Request.Path, context.RequestAborted);

            if (freshness is { } value)
            {
                var declared = value.CacheControl;
                context.Response.Headers.CacheControl = declared;

                context.Response.OnStarting(static state =>
                {
                    var (response, declared) = ((HttpResponse, string))state;
                    // Only what this wrote, and only when the answer stopped being a page:
                    // a static asset answering 304 has a Cache-Control of its own to keep.
                    if (response.StatusCode != StatusCodes.Status200OK &&
                        response.Headers.CacheControl == declared)
                        response.Headers.CacheControl = default;
                    return Task.CompletedTask;
                }, (context.Response, declared));
            }
            else
            {
                // Nothing here declares a freshness — and a status-code re-execution
                // arrives with the original path's declaration still on the response.
                context.Response.Headers.CacheControl = default;
            }

            await next(context);
        });
}
