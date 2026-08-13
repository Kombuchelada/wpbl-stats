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

# One ruleset, holding one rule. Cloudflare allows one ruleset per phase per zone, and the
# Free plan allows ten rules in it (checked 2026-08-13) — the state-driven design in
# ADR-0007 exists partly so that stays at one however many routes the site grows. Tiering
# by route shape here was the rejected alternative: it gets player pages wrong, which is
# 22% of human reads, and it needs a human to rewrite this file every September as a
# season completes.
#
# Nothing purges. A purge hung off the data version — the design that suggests itself, and
# the one #48 asked for — would have purged the whole zone 1,440 times a day; see ADR-0007
# and #94 for why. What replaces it is each response stating its own lifetime, and this
# rule agreeing to be bound by it.
#
# Unlike the zone settings next door, deleting this block *does* put the zone back: a
# ruleset is a real resource and destroying it returns HTML to `dynamic`, silently and
# site-wide, with every page still politely declaring a freshness nothing reads. There is
# no error and no test that fails; the tell is `cf-cache-status: DYNAMIC` on a page.
#
# Not applied at the time of writing (#48) — this ships with the rest of epic #93, and the
# check on the day is `curl -sI https://wpblstats.com/` against the public hostname rather
# than anything in the test suite, for the reason #71 taught.
resource "cloudflare_ruleset" "cache" {
  zone_id     = cloudflare_zone.wpblstats.id
  name        = "Cache rules"
  description = "Let pages declare their own freshness (ADR-0007)"
  kind        = "zone"
  phase       = "http_request_cache_settings"

  rules = [{
    ref         = "pages_declare_their_own_freshness"
    description = "HTML is cacheable for exactly as long as the page said it was"
    enabled     = true

    # Extensionless paths are the site's pages and nothing else it serves: every asset,
    # the favicons, the framework files, the scoped stylesheet, /sitemap.xml and
    # /robots.txt carry an extension, so they are left with whatever caching they already
    # have rather than quietly moved onto this rule -- 65% hit for the assets Cloudflare
    # caches by extension, and nothing at all for the two text files, which is what those
    # two had before this rule existed. `matches` would express this more directly and is
    # Business-and-above, which this zone is not.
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
      # Eligible, which is not the same as cached: how long anything is kept comes off the
      # response's own `Cache-Control`, which is the point of the whole design. What
      # eligibility does *not* mean is "cached only if the origin asked" — a response with
      # no directives at all falls back to Cloudflare's default TTL, which is why /health
      # is carved out of the expression above and why the non-200s below are pinned. Every
      # other 200 on an extensionless path is a page, and every page declares itself (#95).
      #
      # The cache key is left at Cloudflare's default, which includes the query string, and
      # has to be: the leaderboards render `?sort=`, `?dir=` and `?players=` server-side,
      # so dropping the query string from the key would serve one reader's sorted table to
      # another who asked for a different one. The cost of the default is that a link
      # shared with a `?utm_source=` on it gets its own entry, which is a miss, not a lie.
      cache = true

      # The origin's answer, in both caches, and never a number typed here. The site
      # computes a page's freshness from the domain state behind it: a box score is
      # settled when its game is, a leaderboard never is while the league is playing. None
      # of that is visible from a URL, so an override here would replace a computed answer
      # with a guess — and would stop the tiers widening by themselves when the 2026 season
      # closes, which is the thing this epic is actually buying (ADR-0007 § Decision 1, 3).
      #
      # `max-age` is flat at 30 seconds and `s-maxage` varies by tier; both come off the
      # response. Respecting the origin in the browser too is what keeps the one cache
      # nothing can purge on the tightest leash.
      edge_ttl = {
        mode = "respect_origin"

        # Errors and permanent redirects are not pages with lifetimes, and neither carries
        # a Cache-Control from the origin, so without these they would take the default
        # TTL. The hazard is the same one the site's own middleware guards: a mistyped
        # player id cached at the edge would answer a real one at the same URL later, and
        # a 301 for a superseded box score is revocable (ADR-0006, #87). -1 is no-store.
        #
        # This does decide something #99 will revisit, so it is deliberate rather than
        # incidental: absorbing the scanner 404s at the edge — 2,606 over eight days, each
        # one a full Blazor render — is what #99 wants, and this ships the conservative
        # half of it. Forced eligibility means the alternative is not "uncached" but "cached
        # for however long Cloudflare defaults to", which is not a number anyone chose for
        # a 404. #99 widens it to one that was.
        status_code_ttl = [
          {
            status_code = 301
            value       = -1
          },
          {
            status_code_range = {
              from = 400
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
  }]
}
