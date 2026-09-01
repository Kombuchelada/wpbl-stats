# The edge cache for HTML, which ADR-0002 named as the scaling story for reference pages
# and which nothing had ever built (#48). Two independent reasons it was not happening:
# the origin sent no `Cache-Control` on HTML, and the Free plan does not cache HTML by
# default however the origin asks. The first is fixed in the site (#95, ADR-0007); this
# file is the second.
#
# Measured over the eight days after go-live: 11,217 HTML requests, 95% of them reaching
# the edge as `dynamic` — a status meaning caching was never even considered. The cost is
# latency rather than load, ~130-190ms of every page load spent on a round trip to nyc3,
# and worse for the 24% of readers who are not in the US.
#
# The second rule is about the other 7.5% of the zone's traffic, which is 404s (#99).

# One ruleset, holding two rules. Cloudflare allows one ruleset per phase per zone, and the
# Free plan allows ten rules in it (checked 2026-08-13) — the state-driven design in
# ADR-0007 exists partly so that stays flat however many routes the site grows. Tiering by
# route shape here was the rejected alternative: it gets player pages wrong, which is 22%
# of human reads, and it needs a human to rewrite this file every September as a season
# completes. The split below is not that: it is pages and not-pages, and the not-pages side
# has no routes in it to keep up with.
#
# Nothing purges. A purge hung off the data version — the design that suggests itself, and
# the one #48 asked for — would have purged the whole zone 1,440 times a day; see ADR-0007
# and #94 for why. What replaces it is each response stating its own lifetime, and these
# rules agreeing to be bound by it.
#
# Unlike the zone settings next door, deleting this block *does* put the zone back: a
# ruleset is a real resource and destroying it returns HTML to `dynamic`, silently and
# site-wide, with every page still politely declaring a freshness nothing reads. There is
# no error and no test that fails; the tell is `cf-cache-status: DYNAMIC` on a page.
#
# Not applied at the time of writing (#48) — this ships with the rest of epic #93, and the
# check on the day is `curl -sI https://wpblstats.com/` against the public hostname rather
# than anything in the test suite, for the reason #71 taught. The #99 half has a check of
# its own: `curl -sI https://wpblstats.com/wp-admin/install.php` twice, which should be a
# 404 reading `cf-cache-status: MISS` and then `HIT`.
resource "cloudflare_ruleset" "cache" {
  zone_id     = cloudflare_zone.wpblstats.id
  name        = "Cache rules"
  description = "Let pages declare their own freshness (ADR-0007)"
  kind        = "zone"
  phase       = "http_request_cache_settings"

  rules = [
    {
      ref         = "pages_declare_their_own_freshness"
      description = "HTML is cacheable for exactly as long as the page said it was"
      enabled     = true

      # Extensionless paths are the site's pages and nothing else it serves: every asset,
      # the favicons, the framework files, the scoped stylesheet, /sitemap.xml, /robots.txt
      # and /llms.txt carry an extension, so they are the rule below's business rather than
      # this one's. `matches` would express this more directly and is Business-and-above,
      # which this zone is not.
      #
      # /health is the carve-out, and it has to be explicit: it short-circuits the pipeline
      # (Program.cs) so it carries no Cache-Control at all, and an eligible response with no
      # cache directives falls back to Cloudflare's default TTL rather than to not caching.
      # A cached health check reports the state of a container that may have died since —
      # and it is 15% of origin requests, so it is the one path here worth naming.
      #
      # Lowercased first, because this has to exclude everything the origin *answers* and
      # not everything it is asked in the spelling we expect: ASP.NET routing is
      # case-insensitive, so /Health returns the same `ok` with the same absent header, and
      # a case-sensitive predicate here would hand exactly that response to the default TTL.
      expression = "(http.request.uri.path.extension eq \"\" and not starts_with(lower(http.request.uri.path), \"/health\"))"

      action = "set_cache_settings"
      action_parameters = {
        # Eligible, which is not the same as cached: how long anything is kept comes off
        # the response's own `Cache-Control`, which is the point of the whole design. What
        # eligibility does *not* mean is "cached only if the origin asked" — a response
        # with no directives at all falls back to Cloudflare's default TTL, which is why
        # /health is carved out of the expression above and why the non-200s below are
        # pinned. Every other 200 on an extensionless path is a page, and every page
        # declares itself (#95).
        #
        # The cache key is left at Cloudflare's default, which includes the query string,
        # and has to be: the leaderboards render `?sort=`, `?dir=` and `?players=`
        # server-side, so dropping the query string from the key would serve one reader's
        # sorted table to another who asked for a different one. The cost of the default is
        # that a link shared with a `?utm_source=` on it gets its own entry, which is a
        # miss, not a lie.
        cache = true

        # The origin's answer, in both caches, and never a number typed here. The site
        # computes a page's freshness from the domain state behind it: a box score is
        # settled when its game is, a leaderboard never is while the league is playing.
        # None of that is visible from a URL, so an override here would replace a computed
        # answer with a guess — and would stop the tiers widening by themselves when the
        # 2026 season closes, which is the thing this epic is actually buying (ADR-0007
        # § Decision 1, 3).
        #
        # `max-age` is flat at 30 seconds and `s-maxage` varies by tier; both come off the
        # response. Respecting the origin in the browser too is what keeps the one cache
        # nothing can purge on the tightest leash.
        edge_ttl = {
          mode = "respect_origin"

          # Errors and permanent redirects are not pages with lifetimes, and none of them
          # carries a Cache-Control from the origin, so without these they would take the
          # default TTL. -1 is no-store. The 301 for a superseded box score is revocable
          # (ADR-0006, #87), which is why it stays there.
          #
          # The 404 is the exception #99 made, and it is a small one on purpose. A page
          # path that is not there is usually a mistyped id, but it is sometimes a real
          # page half an ingest poll early — a player the site has not read yet answers 404
          # at the URL she will have — so it is held to the same minute every page on the
          # site is allowed (ADR-0007 point 7) rather than to the hour the scanner paths
          # below get. A minute still absorbs a burst, which is the shape scanner traffic
          # arrives in; what it does not do is outlive the ingest that makes the page real.
          #
          # So the sweep's extensionless paths — /wp-admin/, /wp-login — are absorbed for a
          # minute rather than an hour, and per datacentre at that. "Stops reaching the
          # origin at all" is not what this buys; it is the flood reduced to one render per
          # path per colo per window, and the window is short where being wrong would show.
          status_code_ttl = [
            {
              status_code = 301
              value       = -1
            },
            {
              status_code_range = {
                from = 400
                to   = 403
              }
              value = -1
            },
            {
              status_code = 404
              value       = 60
            },
            {
              status_code_range = {
                from = 405
                to   = 499
              }
              value = -1
            },
            {
              status_code_range = {
                from = 500
                to   = 599
              }
              value = -1
            },
          ]
        }

        browser_ttl = {
          mode = "respect_origin"
        }

        # Adherence to RFC 7234, asserted rather than bought: it is the default below
        # Enterprise and only *disabling* it is gated, so this is documentation of what the
        # whole design leans on. It is also why Caddy strips the origin's `Age` (#96) —
        # Cloudflare subtracts that from our lifetime, and a response can arrive already
        # stale and never cache at all.
        origin_cache_control = true

        # Serve the stale copy while asking the origin for a new one. This is the half of
        # the work that is about resilience rather than latency: the five 522 bursts on
        # 2026-08-06/07 were reader-visible errors only because there was nothing cached to
        # serve in the origin's place. Always Online is not this — on the Free plan it
        # crawls via the Internet Archive once every 30 days and cannot serve dynamic
        # content (ADR-0007).
        serve_stale = {
          disable_stale_while_updating = false
        }
      }
    },
    {
      ref         = "non_page_paths_absorb_their_404s"
      description = "Nothing here is a page, so a 404 here is permanent"
      enabled     = true

      # Everything the origin is asked for that is not a page: the assets, and the
      # WordPress installer a .NET site has never had. The two populations share a rule
      # because they share the only thing it decides — the origin's own answer is
      # respected, and a 404 is held long enough that the next thousand asks never arrive
      # (#99).
      #
      # 7.5% of all requests to the zone were 404s: 2,606 over eight days, one IP asking
      # for /wp-admin/install.php 732 times and the usual wlwmanifest.xml sweep across a
      # dozen invented prefixes. Every one of them reached the origin and got a full Blazor
      # render, because UseStatusCodePagesWithReExecute re-runs the pipeline to produce the
      # friendly /not-found page — which stays, being a reader-facing surface. The rule
      # above cannot absorb any of that: those paths carry an extension and it matches only
      # extensionless ones. Hence a second rule rather than a wider number in the first.
      #
      # Splitting them this way is also what lets the two 404s be different lengths, which
      # they have to be. Every route this site serves is extensionless, so a 404 here can
      # never become a page and an hour is safe; a 404 up there can, and gets a minute.
      #
      # /sitemap.xml, /robots.txt and /llms.txt are carved out for the reason /health is
      # carved out of the rule above: they are the only 200s here the origin sends with no
      # Cache-Control at all, and eligibility without directives means Cloudflare's default
      # TTL rather than no caching. Naming the three paths rather than their extensions is
      # deliberate — the sweep asks for .xml and .txt files too, so an extension-shaped
      # carve-out would let the flood straight back in. Lowercased, because ASP.NET answers
      # /Sitemap.xml with the same headerless body.
      #
      # This does retire something #48 said, and it is worth saying so plainly rather than
      # leaving it to be discovered: that rule left every extension-bearing path "with
      # whatever caching they already have", and this one takes the assets into the same
      # design as everything else — the origin's answer, and nothing typed here. What makes
      # that safe is that MapStaticAssets sends a Cache-Control on everything it serves, so
      # there is an answer to respect; that is demonstrated by a test rather than asserted
      # here (AssetPolicyTests.EveryAssetSaysHowLongItMayBeKept), because the two files
      # carved out above are exactly what it looks like when it is not true. It also means
      # extensions Cloudflare does not cache by default are now cached to their own stated
      # lifetime, and that serve-stale covers them — one request served from a stale copy
      # while the origin is asked, which is the bargain the pages already take.
      expression = "(http.request.uri.path.extension ne \"\" and not (lower(http.request.uri.path) in {\"/sitemap.xml\" \"/robots.txt\" \"/llms.txt\"}))"

      action = "set_cache_settings"
      action_parameters = {
        cache = true

        edge_ttl = {
          mode = "respect_origin"

          # An hour for the 404, which is the whole ticket. The sweep that cost 469 origin
          # renders arrives in bursts of minutes, so an hour absorbs a burst outright and
          # then some; a day would absorb barely more, and would outlive a deploy that adds
          # a file someone had already asked for. Nothing here needs a purge to correct it
          # within the hour, and purge-on-deploy stays available if something ever does
          # (ADR-0007 point 4).
          #
          # Everything else is pinned exactly as it is above: an error is not a page with a
          # lifetime, and a response with no directives would otherwise take Cloudflare's
          # default TTL. -1 is no-store.
          status_code_ttl = [
            {
              status_code = 301
              value       = -1
            },
            {
              status_code_range = {
                from = 400
                to   = 403
              }
              value = -1
            },
            {
              status_code = 404
              value       = 3600
            },
            {
              status_code_range = {
                from = 405
                to   = 499
              }
              value = -1
            },
            {
              status_code_range = {
                from = 500
                to   = 599
              }
              value = -1
            },
          ]
        }

        browser_ttl = {
          mode = "respect_origin"
        }

        origin_cache_control = true

        serve_stale = {
          disable_stale_while_updating = false
        }
      }
    },
  ]
}
