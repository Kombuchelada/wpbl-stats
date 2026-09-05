# Who visits, and how we know

There are two records of traffic to `wpblstats.com`, and neither is a superset of the
other. Most wrong conclusions about this site's audience have come from forgetting which
question belongs to which source, so that is the first section rather than the last.

| | Origin access log | Cloudflare |
| --- | --- | --- |
| Where | `/var/log/wpbl/caddy/access.log` on the droplet, mirrored to Homelab | GraphQL API, `api.cloudflare.com/client/v4/graphql` |
| Retention | 30 days on the box, indefinite on Homelab | 8 days detailed, 365 days of daily totals — and, since 2026-08-19, indefinite on Homelab too, for the two series [pulled nightly](#the-second-long-copy-the-edge-analytics-store-116) (which is also where the site's own nightly freshness snapshot lands, from neither of these two sources) |
| Sampling | None. Every request that reached us | Adaptive sampling on the detailed datasets |
| Sees | Cache **misses** only, since 2026-08-13 — how long we took, and where those readers came from | Everything that reached the edge, including what never reached us |

## The edge cache changed what the origin log is (2026-08-13)

Read this before any query below, and before comparing any number across that date.

Until #93 shipped, HTML reached the edge as `dynamic` on 95% of requests, so the origin
log was very nearly a census: one line per page view. It is not any more. HTML is now
cached at the edge, so **a cached page view leaves no line in this file at all**. What
remains is misses, `/health`, and anything uncacheable.

Three consequences, in the order they will mislead you:

- **Origin request counts are no longer a traffic measure.** They are a function of the
  TTLs in `terraform/cache.tf` and the hit ratio. A quiet week and a well-cached week look
  identical here. Page views come from the beacon now; this file is a denominator only for
  questions about the origin itself.
- **Every rate expressed over origin requests has a discontinuity at 2026-08-13.** The 404
  share falls because #99 lets the edge absorb the repeats, not because scanners stopped.
  `/health` was 15% of origin requests and never caches, so its *share* rises on its own.
  The zone's cache hit ratio jumps for the same reason — the 35–57% measured before was
  assets at 65% averaged with HTML at ~0%, and HTML has now joined the numerator.
- **What is left is a biased sample, biased cold.** A miss is by definition the render
  nobody had cached, so origin `duration` now over-represents the expensive end.

None of this makes the log less worth keeping. It makes it a different instrument: the
record of what the origin did, rather than of what readers read.

## What only the origin log can answer

- **Where did this traffic come from?** `Referer` is in the log. Cloudflare's
  `clientRefererHost` is `authz`-denied below Enterprise, so there is no other way to
  attribute a spike to Hacker News, Reddit or a search engine. This is still the single
  best reason the log exists — but since 2026-08-13 it sees referrers **on cache misses
  only**, so every referrer count here is a floor rather than a total, and the shortfall
  is largest for exactly the popular pages a referrer spike lands on. A spike is still
  visible and still attributable; its *size* is not comparable to one measured before that
  date.
- **Was it us that was slow?** `duration` is time spent inside Caddy and the web host.
  Cloudflare reports edge status; only this separates a slow page from a slow network.
  Read as a distribution it is now biased cold — misses skip the output cache's cheap
  path — so treat a rising p50 here as a question rather than a regression, and check
  `originResponseDurationMs` at the edge before believing it.
- **What was being requested when that error happened?** The 500 at 07:31Z on 2026-08-05
  (#61) could not be investigated because nothing on the box recorded requests. Now the
  access log and the web container's own log share a clock.
- **What did it look like a season ago?** Cloudflare keeps 8 days of detail. Homelab keeps
  everything. Season-over-season questions are the reason the long copy exists, and they
  are also where the 2026-08-13 discontinuity does the most damage — a year-on-year chart
  drawn from origin request counts will show a cliff that is the cache, not the audience.
  Compare rates within an era, or use the beacon, or filter to a route that never caches.

## What only Cloudflare can answer

- **Is this a browser or a script?** Two of the tells that have actually worked are
  invisible here. The visitor's HTTP version — real browsers arrive on h2/h3, crude
  scrapers on 1.1 — is a property of the visitor's connection to the *edge*; Caddy sees
  the edge's connection to us and there is no header carrying the original. And "never
  fetched CSS or JS" breaks because the edge answers those from cache, so a genuine
  first-time visitor reaches this log looking exactly like a one-shot scraper. Since
  2026-08-13 that tell is gone entirely rather than merely weak: the page is cached too,
  so a real reader can leave *no* line here, and the sessions query below now finds
  scrapers far more readily than people.
- **How many were people?** The `/cdn-cgi/rum` beacon is terminated at the edge and will
  never appear in this file. It remains the honest human count — and after 2026-08-13 it
  is the *only* page-view count, since the origin no longer sees cached reads. Two
  corrections, both measured on 2026-08-13:
  - **About 10% of beacon requests answer `404` rather than `204`**, steady on every day
    since launch rather than a regression, so a beacon-derived human count is a slight
    *undercount*. Treat it as a floor, which is the direction that keeps the conclusion
    safe.
  - **Edge caching does not break it.** Verified on the day the Cache Rule went live: the
    beacon is injected on `cf-cache-status: HIT` as well as `MISS`. Checking that with
    `curl` will show nothing and mean nothing — injection is gated on a browser
    `User-Agent`, so use one before concluding the beacon has stopped.
- **How many read it without asking anyone?** New blind spot, and it belongs to neither
  record: `max-age=30` means a reader who reloads inside 30 seconds is served by their own
  browser and reaches the origin *and* the edge not at all. Small, but it makes both
  sources floors rather than totals.
- **What was turned away?** Anything blocked, challenged or rate-limited died at the edge.
  This log systematically *undercounts* hostile traffic.
- **What happened when we were down?** The `522`s are, by definition, requests that never
  arrived.
- **How much did the edge serve for us?** Cached hits never reach the origin, so total
  request volume and cache hit ratio are edge questions — and since 2026-08-13 that covers
  most page views, not just assets. `cacheStatus` on `httpRequestsAdaptive` is the field
  that makes the origin log interpretable at all now: it is the only way to learn what
  fraction of reads the origin never saw, which is the multiplier every count below is
  missing.

## What the log records

One JSON object per request, from the two `https://` site blocks in `Caddyfile` — the
admin healthcheck is on the admin listener, not a site, so it is excluded by construction
rather than by a filter. `request.host` tells the apex and `www` apart.

```json
{
  "level": "info", "ts": 1786143557.46,
  "request": {
    "remote_ip": "172.71.x.x", "client_ip": "172.71.x.x",
    "proto": "HTTP/2.0", "method": "GET",
    "host": "wpblstats.com", "uri": "/players/abc123",
    "headers": {
      "Cf-Connecting-Ip": ["203.0.113.9"], "Cf-Ipcountry": ["US"],
      "Cf-Ray": ["a279d12f5ba62eed-LAX"], "Referer": ["https://news.ycombinator.com/"],
      "User-Agent": ["Mozilla/5.0 …"], "Accept-Language": ["en-US,en;q=0.9"]
    }
  },
  "duration": 0.031, "size": 14203, "status": 200
}
```

Three things to know before writing a query against it:

- **Header values are arrays, and keys are canonicalised.** `Cf-Connecting-Ip`, not
  `CF-Connecting-IP`. Always index the first element.
- **`remote_ip` and `client_ip` are Cloudflare edge addresses**, on every single line.
  The visitor is `Cf-Connecting-Ip`, and it is trustworthy only because
  `terraform/firewall.tf` admits Cloudflare's ranges alone.
- **`level` is `error` for 5xx**, `info` otherwise — a free filter for the interesting
  lines.

UptimeRobot's `/health` probe is in here too, 288 times a day. It is real traffic and
deleting it at write time would be irreversible, so the queries below exclude it instead.

## Reading it on the box

For a quick look, nothing needs to come down. `jq` is on the box, and these connect as
`deploy` rather than root — the log is group-readable by `wpbl`, which `deploy` is in.

```sh
# Top pages today, ignoring the uptime monitor and asset requests
ssh deploy@wpbl-stats-1 "jq -r 'select(.request.uri|test(\"^/(health|css|js|fonts|favicon)\")|not) | .request.uri' /var/log/wpbl/caddy/access.log | sort | uniq -c | sort -rn | head -20"

# Where visitors came from — the question no Cloudflare plan below Enterprise answers
ssh deploy@wpbl-stats-1 "jq -r '.request.headers.Referer[0]? // empty' /var/log/wpbl/caddy/access.log | sort | uniq -c | sort -rn"

# Errors, with enough context to act on
ssh deploy@wpbl-stats-1 "jq -c 'select(.level==\"error\") | {ts, uri:.request.uri, status, ua:.request.headers.\"User-Agent\"[0]}' /var/log/wpbl/caddy/access.log"

# The slowest responses we served, worst first
ssh deploy@wpbl-stats-1 "jq -r '[.duration, .request.uri] | @tsv' /var/log/wpbl/caddy/access.log | sort -rn | head -20"
```

## The long copy, on Homelab

`scripts/access-log-pull.sh` mirrors the directory nightly at 05:30 into
`$WPBL_DATA_ROOT/wpbl-only/wpbl-access` — under the Vault's contract directory since #114, which
is what gets this log off Homelab at all (see [visitor
addresses](#visitor-addresses-and-how-long-we-keep-them) below). A symlink at the old
`$WPBL_DATA_ROOT/backups/wpbl-access` keeps existing recipes and cron lines working. It never
passes `--delete`, so the droplet's 30-day
expiry does not propagate into the copy that is supposed to outlive it — read that
script's header before changing either half of that sentence.

Because rsync mirrors rather than appends, the destination is never double-counted: when
Caddy rolls, the old lines move into a `.gz` that gets fetched and `access.log` starts
empty. So a query can safely point at the whole directory.

```sh
./scripts/access-log-pull.sh            # by hand, any time
DRY_RUN=1 ./scripts/access-log-pull.sh  # what would transfer
```

**Query it with DuckDB**, which reads newline-delimited JSON and gzip directly, with no
server, no port and no login:

```sh
duckdb   # apt-get install duckdb, or grab the single binary
```

```sql
-- One view over every log file, live and rolled. sample_size=-1 matters: DuckDB infers
-- the schema from a sample by default, and a small sample drops headers that only some
-- requests carry.
create view access as
select * from read_json('$WPBL_DATA_ROOT/wpbl-only/wpbl-access/access*.log*',
                        format='newline_delimited', sample_size=-1);

-- Headers are read through JSON paths rather than as struct fields, and that is not
-- style. DuckDB types request.headers as a struct of exactly the keys it saw, so
-- `request.headers."Referer"[1]` does not return null when no request carried a
-- Referer — it fails to bind, and the whole view errors. The JSON path yields null
-- instead, which is what a header nobody sent actually means. (Found on the first real
-- query against this log, which held one line and no Referer.)
--
-- Two more things that bite: JSON paths are 0-indexed here while DuckDB lists are
-- 1-indexed, and `at` is a reserved word, hence at_utc.
create view req as
select to_timestamp(ts)                                       as at_utc,
       request.uri                                            as uri,
       request.host                                           as host,
       status, duration, size,
       to_json(request.headers) ->> '$."Cf-Connecting-Ip"[0]' as ip,
       to_json(request.headers) ->> '$."Cf-Ipcountry"[0]'     as country,
       to_json(request.headers) ->> '$."Referer"[0]'          as referer,
       to_json(request.headers) ->> '$."User-Agent"[0]'       as ua
from access
where request.uri not like '/health%';
```

Every query here counts **origin requests**, which since 2026-08-13 means cache misses.
None of them counts reads. Where that changes the answer rather than just the number, it
is said in the comment.

```sql
-- Origin requests by day. NOT traffic by day: the 2026-08-13 step down is the edge
-- cache starting to absorb page views, and nothing about the audience.
select at_utc::date as day, count(*) as requests, count(distinct ip) as ips
from req group by 1 order by 1;

-- Which players and teams people actually read. Ranking survives caching better than
-- counts do — every page under these routes is on the same tier in cache.tf, so they
-- are undercounted by roughly the same factor. Read the order, not the magnitude.
select uri, count(*) c, count(distinct ip) ips
from req where uri like '/players/%' or uri like '/teams/%'
group by 1 order by c desc limit 25;

-- Referrers, excluding our own pages linking to each other. A floor since 2026-08-13:
-- a reader who lands on a cached page brings their Referer no further than the edge.
select referer, count(*) c from req
where referer is not null and referer not like 'https://wpblstats.com%'
group by 1 order by c desc;

-- Slowest routes, which is where the output cache stops covering us. Now doubly a
-- cold-path view: these are misses at the edge, so an average here sits above what a
-- typical reader waited.
select uri, count(*) c, round(avg(duration)*1000) avg_ms, round(max(duration)*1000) max_ms
from req group by 1 having c > 20 order by avg_ms desc limit 20;

-- Sessions rather than drive-bys: IPs that read more than one page. Weakest of these
-- after 2026-08-13 — a person reading five cached pages may appear here once or not at
-- all, while a scraper that misses on every request appears in full. Reaching for this
-- to size the human audience will now overstate the bot share.
select ip, count(distinct uri) pages, min(at_utc) first_seen
from req group by 1 having pages > 1 order by pages desc;
```

## The second long copy: the edge analytics store (#116)

The access log above is the long copy of what the **origin** did. Since 2026-08-13 that is
no longer the same thing as what readers read, and the only record of the difference is at
Cloudflare, which keeps 8 days of it. `scripts/edge-analytics-pull.sh` runs on Homelab at
06:00 nightly and writes that detail to `$WPBL_DATA_ROOT/wpbl-only/wpbl-edge` before it expires.
Read its header before changing it; it is dense on purpose, and three of the traps it names
have each cost a session.

**Its own second copy is the Vault, and the path is how.** The store is under
`$WPBL_DATA_ROOT/wpbl-only/`, which is the contract
[ADR-0009](../docs/adr/0009-homelab-only-data-leaves-homelab-encrypted.md) defines: being
in that directory is the entire act of enrolling something for the nightly encrypted push
off this machine, and there is no list anywhere to add it to as well. #118 asked instead
for a DigitalOcean Spaces bucket of its own; ADR-0009 rejects a second Spaces bucket by
name, because no key there can write without also being able to delete, and the point of
an off-site copy is that the machine making it cannot destroy it. Move this destination
out from under `wpbl-only` and the off-site copy stops with nothing to say so.

Two things to know about the state of that today. The Vault is **built but not deployed** —
`scripts/wizard-vault.sh` has not been run, so no bucket, key or cron line exists and the
store still has exactly one copy on one disk. Being in the right directory now means it is
swept from the first night the Vault is stood up, rather than remembered then. And the
job's own `pull.log` is deliberately **not** in the store: it stays at
`$WPBL_DATA_ROOT/backups/wpbl-edge/pull.log`, one tree over, because the push reads the directory
while the pull may still be appending to it — the same trap `scripts/access-log-pull.sh`
names, and the only reason that `backups/` directory still exists.

Three series, one gzipped NDJSON file per (series, UTC day), so a re-run overwrites exactly
one day and never double-counts:

| File | Fields | Source |
| --- | --- | --- |
| `readership-<day>.ndjson.gz` | `date, path, cacheStatus, count` | `httpRequestsAdaptiveGroups`, grouped at the source |
| `crawlers-<day>.ndjson.gz` | `date, asn, asnDescription, userAgent, count` | raw `httpRequestsAdaptive`, grouped in the job |
| `freshness-<day>.ndjson.gz` | `date, path, tier` | the site's own admin listener, once a night (#119) |

**`clientIP` is never in the crawler projection** — not requested, not received, not
written. This store therefore holds no personal data and has no retention policy, which is
the whole reason it can be kept forever. Adding a visitor identifier to it would quietly
convert it into something governed by the section at the bottom of this file. Debug against
the access log, which is already the place for that.

`clientAsn` is `authz`-denied on the *grouped* dataset for this zone, which is why the
crawler series reads raw and aggregates locally rather than asking the API to do it.

### The freshness series is the origin's, not Cloudflare's (#119)

`freshness-<day>.ndjson.gz` is a nightly census of **which page is on which freshness tier**
— one row per page, the same tier `PageFreshness` computes for a request (ADR-0007). It is
the other half of what #120 has to join: `readership` says how often a path was read,
`freshness` says what the site would have been willing to cache it for that day.

It comes off an **admin listener** on the web process — a second Kestrel binding on 8081 —
fetched by the same nightly job over SSH:

```sh
ssh deploy@wpbl-stats-1 curl -sS http://127.0.0.1:8081/internal/page-freshness
```

Three properties of that sentence are decisions rather than plumbing:

- **Not on the site, and not a response header.** The tiering scheme is how this site
  decides what is settled, and serving it would show that to Cloudflare and to every reader.
  A header would also mean deleting the `resp_headers delete` line in the Caddyfile and then
  curating everything else it currently removes for free.
- **Not in the access log, by construction.** The log directive is imported into site blocks
  only; no site block covers 8081, so this nightly GET cannot appear in the file the way the
  admin healthcheck cannot.
- **Not a database connection from Homelab.** The question is a few hundred strings and the
  job holds an unprivileged SSH login it already has for the access-log pull. A Postgres
  credential, or `docker exec` (which needs the docker group), would both be more authority
  than the question needs. The port is published on the droplet's **loopback only**
  (`deploy/docker-compose.prod.yml`).

**A missed night is gone.** `game.Settled` is computed from the row as it stands and nothing
keeps a transition history, so unlike the two Cloudflare series there is no backfill and no
re-derivation: a night without a snapshot is a permanent hole in the record. The job leaves
a day it already holds alone — the first snapshot of a day is the one kept — and
`EDGE_ANALYTICS_REDO=1` overwrites it with a *later* measurement wearing the same date.

Until the endpoint reaches production the fetch is refused — a stack that predates the
change binds 8080 alone, so curl gets a refused connection; a stack with the port but an
older image answers 404 — and the job logs the skip and carries on. That tolerance ends on
`EDGE_ANALYTICS_FRESHNESS_DEPLOYED_BY` (2026-09-19), after which either symptom fails the
run and trips the switch. A skip with no expiry is a job that reports success while
collecting nothing.

The crawler series has a truncation guard and the readership series does not, and that
asymmetry is deliberate: readership cardinality is bounded by the route list (177 rows on
2026-08-12 against a 10,000 cap), while raw rows scale with traffic. A crawler day coming
back at ≥90% of the cap is refused and nothing is written for it — a missing day gets
re-pulled or trips the switch, a silently partial one becomes a permanently wrong number.

```sh
./scripts/edge-analytics-pull.sh                    # by hand, any time; fills gaps only
DRY_RUN=1 ./scripts/edge-analytics-pull.sh          # what it would fetch
EDGE_ANALYTICS_REDO=1 ./scripts/edge-analytics-pull.sh   # re-pull days already held
```

**Query it with DuckDB**, the same way as the access log:

```sql
create view readership as select * from
  read_json('$WPBL_DATA_ROOT/wpbl-only/wpbl-edge/readership-*.ndjson.gz',
            format='newline_delimited', sample_size=-1);
create view crawlers as select * from
  read_json('$WPBL_DATA_ROOT/wpbl-only/wpbl-edge/crawlers-*.ndjson.gz',
            format='newline_delimited', sample_size=-1);
create view freshness as select * from
  read_json('$WPBL_DATA_ROOT/wpbl-only/wpbl-edge/freshness-*.ndjson.gz',
            format='newline_delimited', sample_size=-1);
```

```sql
-- What was actually read, cache and all. This is the number the origin log stopped
-- being able to produce on 2026-08-13.
select path, sum(count) as reads from readership
where path like '/players/%' or path like '/teams/%'
group by 1 order by reads desc limit 25;

-- The miss rate per route, which is the multiplier the origin log is missing: an
-- origin-derived count of a route is roughly `miss_share` of the truth.
select path, sum(count) as reads,
       round(sum(count) filter (where cacheStatus in ('miss','expired','dynamic','none'))
             * 1.0 / sum(count), 3) as miss_share
from readership group by 1 having reads > 50 order by reads desc;

-- Who is asking. `groups` is a DuckDB reserved word, so do not alias a count to it —
-- it is a parser error rather than a column.
select asnDescription, sum(count) as requests, count(*) as agents
from crawlers group by 1 order by requests desc limit 20;

-- The join #119 exists for: how much reading happened on each tier. Reads on a tier that
-- is settled are reads a longer TTL could have served from the edge; reads on `Live` are
-- the ones no widening would ever have touched. Both keys are (date, path).
select f.tier, sum(r.count) as reads, count(distinct r.path) as paths
from readership r join freshness f on f.date = r.date and f.path = r.path
group by 1 order by reads desc;

-- How long a page actually stayed on the tier it is on — the input to a TTL argument, and
-- the reason a night with no snapshot cannot be filled in later.
select path, tier, min(date) as from_day, max(date) as to_day, count(*) as nights
from freshness group by 1, 2 order by path, from_day;
```

**The two series do not agree on a day's total, and must not be divided into each other.**
Summing `count` over a day gives ~25% more from `readership` than from `crawlers` — the
ratio ran 0.73–0.84 across 2026-08-11..18, stably. The grouped dataset's `count` is
sample-weighted; the raw dataset hands back the sampled rows themselves, and
`sampleInterval` is not a field on it (see the traps below), so there is nothing to
reweight by. Crawler counts are a **floor**. Use `readership` for how much and `crawlers`
for who, and in what proportion.

Two dates in this store are not what they look like, and both are also in its own
`README.md`:

- **2026-08-06 to 2026-08-10 do not exist and never will.** Retention is a rolling 8-day
  *timestamp* cutoff (`notOlderThan: 691200`), not a calendar boundary, and those days
  expired before any job existed to pull them. Nothing is missing by mistake.
- **2026-08-11 covers 12:00Z–24:00Z only.** It was rescued by hand on 2026-08-19, hours
  before it expired, and converted into this format. Every other day is a full UTC day, so
  any per-day rate that includes 08-11 compares half a day with whole ones. It is
  deliberately *not* filed under a different name — a file the glob misses is a file nobody
  remembers exists.

That leaves 08-11 (half) and 08-12 (whole) as the only surviving measurement of this site's
pre-cache era, since 08-13 straddles the Cache Rule flip at 22:00Z. Anything #115 wants to
say about what caching bought is measured from those two days or from nothing.

## The Cloudflare side

Read-only Analytics token at `~/.config/wpbl/cf-analytics.token` — the Terraform token has
no analytics scope. Zone `82db33ccc719a5413dbb5be2c4f8e86f`.

**Use `httpRequestsAdaptive`, not `httpRequestsAdaptiveGroups`.** The raw dataset is one
row per request, is enabled on the Free plan, and exposes fields the grouped one refuses —
including `clientAsn`, which is how you separate a datacenter from a phone. Every
investigation before 2026-08-07 used the grouped variant and concluded those fields were
Pro-only. They are not.

```sh
TOK=$(cat ~/.config/wpbl/cf-analytics.token)
curl -s -X POST https://api.cloudflare.com/client/v4/graphql \
  -H "Authorization: Bearer $TOK" -H 'Content-Type: application/json' \
  --data '{"query":"{ viewer { zones(filter:{zoneTag:\"82db33ccc719a5413dbb5be2c4f8e86f\"}) { httpRequestsAdaptive(limit:10000, filter:{datetime_geq:\"2026-08-07T00:00:00Z\", datetime_lt:\"2026-08-08T00:00:00Z\"}) { datetime clientIP clientAsn clientASNDescription clientCountryName clientRequestPath clientRequestHTTPProtocol userAgent edgeResponseStatus cacheStatus originResponseDurationMs } } } }"}'
```

**The miss-rate query, which is what makes the origin log usable now.** Group a day's HTML
requests by `cacheStatus` and you have the multiplier the origin log is missing: if a
quarter of reads miss, an origin-derived count of that route is roughly a quarter of the
truth. Do it per route rather than zone-wide — `/` and `/leaders/*` sit on a different
tier from a settled box score, so they miss at different rates.

```graphql
{ viewer { zones(filter:{zoneTag:"82db33cc…"}) {
    httpRequestsAdaptiveGroups(limit:10000,
      filter:{datetime_geq:"2026-08-14T00:00:00Z", datetime_lt:"2026-08-15T00:00:00Z"}) {
        count
        dimensions { cacheStatus clientRequestPath }
} } } }
```

This is the grouped dataset on purpose — the one case where it is the right tool, since
the question is counts by dimension rather than per-request fields.

Ask the API for its own limits rather than inferring them from failures:

```graphql
{ viewer { zones(filter:{zoneTag:"82db33cc…"}) { settings {
    httpRequestsAdaptive { enabled maxDuration maxNumberOfFields maxPageSize notOlderThan }
} } } }
```

On the Free plan, as of 2026-08-07:

| Dataset | Retention | Max query span |
| --- | --- | --- |
| `httpRequestsAdaptive` (raw) | 8 days | 1 day |
| `httpRequestsAdaptiveGroups` | 8 days | 1 day |
| `httpRequests1hGroups` | 3 days | 3 days |
| `httpRequests1dGroups` | 365 days | 365 days |
| `firewallEventsAdaptive` | 15 days | 1 day |

Working on Free: `clientAsn`, `clientASNDescription`, `cacheStatus`, `originResponseStatus`,
`originResponseDurationMs`, `clientDeviceType`, `clientRequestHTTPProtocol`,
`clientSSLProtocol`, `securityAction`, `requestSource`.

Denied on Free: `botScore`, `ja3Hash`, `ja4`, `clientRefererHost`, `edgeTimeToFirstByteMs`,
`edgeResponseContentTypeName`.

Four traps that have cost time. The **1-day query span** means multi-day comparisons need
one call per day, and **`limit: 50` truncates exactly the long tail of one-shot IPs** that
most traffic questions are about — use `limit: 10000`.

The other two both surface as errors that read like something else:

- **`sampleInterval` is not a field on `httpRequestsAdaptive`.** Asking for it fails the
  whole query with `unknown field "sampleInterval"` rather than omitting it. The adaptive
  datasets *are* sampled, so wanting the sample rate is the natural instinct; it is not
  available here, and an exact count quoted from raw carries that caveat unresolved.
- **`datetime_lt` needs a zero-padded day.** A day-at-a-time loop that computes the next
  day arithmetically yields `2026-08-7`, and the API rejects it as
  `datetime_lt: not an iso8601 time` — which reads as a malformed *timestamp* rather than
  a malformed *date*, and sends you looking at the wrong end of the string.

Two more, learned while building the nightly pull (#116):

- **Retention is a rolling timestamp, not a calendar boundary.** `notOlderThan` is 691200
  seconds, subtracted from *now*, so asking at 13:00Z for a day that began at 00:00Z eight
  days back is refused with a `quota` error — "cannot request data older than 1w1d" — and
  the answer is a refusal, not a short one. The oldest *complete* UTC day available at any
  hour is therefore today-minus-**7**, never today-minus-8. Backfill windows sized in
  calendar days lose a day they think they have.
- **A settled day re-pulls identically.** Two pulls of 2026-08-12 taken hours apart matched
  to the row, in both series, so re-running a day is safe and a differing re-pull would be
  a finding rather than sampling noise. Do not assume the adaptive sampling makes these
  numbers irreproducible; it does not, once the day is closed.

**Cloudflare's "unique visitors" is unique IPs.** It is not a count of people, and cellular
addresses rotate. The honest human count is still the RUM beacon.

### Paying Cloudflare does not fix the gaps

Checked 2026-08-07, in case it comes up again. Pro ($20–25/mo) buys Super Bot Fight
Mode — challenges, no exposed score — and a longer Security Analytics window. Business
($200–250/mo) buys Instant Logs, a live tail that retains nothing when you close it.
Logpush, `botScore` and JA3/JA4 fingerprints are **Enterprise-only**, no public price,
reported entry around $3,000–5,000/mo. The one field genuinely worth money is the
referrer, and the origin log has it for free — though since 2026-08-13 it has it only on
misses, which narrows that argument without overturning it. Worth re-checking if referrer
attribution ever becomes the thing a decision rests on.

## Visitor addresses, and how long we keep them

The log contains `Cf-Connecting-Ip`, so it is personal data wherever it sits. Two
deliberate decisions:

**Thirty days on the droplet** (`roll_keep_for 720h`). It is an internet-facing box, and
this is the amount that covers an investigation without turning the machine into an
archive of who read what.

**Indefinitely on Homelab**, which is the point of the pull — season-over-season questions
need the years. Homelab has no public address and the copy is root-then-owner-readable
on a disk that already holds the Archive.

The logs deliberately do **not** go to the Spaces bucket. The Archive is the league's
public record and is pulled to a second machine and read by the site itself; visitor IP
addresses have no business in it, and #62's "decide deliberately" is decided here.

**They do leave Homelab, encrypted** (#114,
[ADR-0009](../docs/adr/0009-homelab-only-data-leaves-homelab-encrypted.md)). Until then the
paragraph above had a hole in it: "indefinitely on Homelab" also meant "and nowhere else",
so the whole traffic history ended with the machine. The answer deals with the decision
above rather than around it — `scripts/vault-push.sh` runs the long copy through an
`rclone crypt` remote nightly, so names and contents are ciphertext before a byte leaves
this machine and the destination is a private Backblaze bucket rather than the league's
record. The addresses are no more readable off Homelab than they were when they never left
it; what changed is that losing the machine no longer loses the years.

If keeping addresses ever stops being wanted, truncate them at the source rather than at
the far end of the pull — `request>headers>Cf-Connecting-Ip ip_mask 24 48` in the
Caddyfile's filter. Country, referrer and per-route counts all survive that; only the
"same visitor" join does not. ADR-0009 considered and rejected exactly this as the answer
to getting the log off-site, for that reason: it spends the same-visitor join everywhere
in order to solve it in one place.
