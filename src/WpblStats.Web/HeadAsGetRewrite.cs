using Microsoft.AspNetCore.Http.Features;

namespace WpblStats.Web;

/// <summary>
/// Answers <c>HEAD</c> everywhere the site answers <c>GET</c> (issue #98).
/// </summary>
public static class HeadAsGetRewrite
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
    /// The method is put back as the response starts, and that is load-bearing rather than
    /// tidiness. Kestrel checks a declared <c>Content-Length</c> against the bytes it was
    /// actually handed unless the request was a <c>HEAD</c> — and every byte a static file
    /// counted went into <see cref="Stream.Null"/>, so a request still claiming to be a
    /// <c>GET</c> at that point would be failed for a response that is exactly correct. As
    /// the response starts rather than on the way back out, because a response can be
    /// completed from inside the pipeline — the unwinding <c>finally</c> would be too late,
    /// and it only puts the method back for anything that reads it after a short circuit.
    /// Kestrel builds the headers just after the callbacks run, so it also gets to suppress
    /// the body itself, which is what makes the discarding below belt and braces.
    /// </para>
    /// <para>
    /// The body is swapped at the feature rather than through <c>Response.Body</c>, because
    /// assigning that back afterwards wraps Kestrel's own feature in a second layer instead
    /// of restoring it. Swapping the feature also covers <c>SendFileAsync</c>, which is the
    /// path a static file would otherwise take straight past a replaced stream and onto the
    /// wire — the one response a <c>HEAD</c> must not carry.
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

            var body = context.Features.GetRequiredFeature<IHttpResponseBodyFeature>();
            context.Request.Method = HttpMethods.Get;
            context.Features.Set<IHttpResponseBodyFeature>(new StreamResponseBodyFeature(Stream.Null));
            context.Response.OnStarting(static state =>
            {
                ((HttpRequest)state).Method = HttpMethods.Head;
                return Task.CompletedTask;
            }, context.Request);

            try
            {
                await next(context);
            }
            finally
            {
                context.Request.Method = HttpMethods.Head;
                context.Features.Set(body);
            }
        });
}
