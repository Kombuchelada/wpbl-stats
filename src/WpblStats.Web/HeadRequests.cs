namespace WpblStats.Web;

/// <summary>
/// Answers <c>HEAD</c> everywhere the site answers <c>GET</c> (issue #98).
/// </summary>
public static class HeadRequests
{
    /// <summary>
    /// Runs a <c>HEAD</c> request through the pipeline as the <c>GET</c> it asks about, and
    /// throws the body away.
    /// </summary>
    /// <remarks>
    /// Link-checkers, preview-fetchers and some crawlers lead with <c>HEAD</c>, and until
    /// this existed every Razor component route refused it — 405 site-wide, which says the
    /// URL is broken rather than that the method is unsupported. #59 fixed <c>/health</c> by
    /// naming both methods on the one route; that does not generalise past a handful of
    /// routes, which is why the problem outlived it. Doing it here rather than in Caddy keeps
    /// the site's protocol behaviour where the rest of it is and where the test suite can
    /// see it (ADR-0002 puts Caddy in front, not in charge).
    /// <para>
    /// Registered ahead of the output cache, so a <c>HEAD</c> and a <c>GET</c> of the same
    /// page share one entry rather than keying two. What is stored is the full response: the
    /// cache wraps the discarding stream and captures the bytes on their way into it, so a
    /// link-checker's probe warms the cache for the readers behind it instead of storing a
    /// blank page.
    /// </para>
    /// <para>
    /// The method is put back before the response finishes, and that is load-bearing rather
    /// than tidiness. Kestrel checks a declared <c>Content-Length</c> against the bytes it
    /// was actually handed unless the request was a <c>HEAD</c> — and every byte a static
    /// file counted went into <see cref="Stream.Null"/>, so a request still claiming to be a
    /// <c>GET</c> at that point would be failed for a response that is exactly correct.
    /// </para>
    /// </remarks>
    public static void UseHeadAsGet(this WebApplication app) =>
        app.Use(async (context, next) =>
        {
            if (!HttpMethods.IsHead(context.Request.Method))
            {
                await next(context);
                return;
            }

            var body = context.Response.Body;
            context.Request.Method = HttpMethods.Get;
            context.Response.Body = Stream.Null;
            try
            {
                await next(context);
            }
            finally
            {
                context.Request.Method = HttpMethods.Head;
                context.Response.Body = body;
            }
        });
}
