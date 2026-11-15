# One droplet under Compose, behind Cloudflare

## Status

Accepted — 2026-08-03. **Built and live since 2026-08-05** (#46): the nameservers moved,
the zone is active, the Origin CA certificate is issued and installed, and the topology
below is what actually serves `wpblstats.com`. The decision is unchanged; the passages
written in anticipation of cutover are marked where they have become history.

**Amended 2026-11-15 by [ADR-0013](0013-ci-is-local-and-github-only-records-the-verdict.md)**: deploys are no longer
CI-driven and there is no registry. See the note at the end; the text above it is left as
it was decided.

## Context

The site ran only on the developer's machine. The WPBL's inaugural season was underway and
being archived, but nothing was public: no one could visit, data freshness depended on a
home desktop staying awake, and the newly purchased `wpblstats.com` pointed at nothing.

The shape of the workload is unusual enough to matter. Reference pages are static SSR and
overwhelmingly cacheable — they change only when a game goes final. Live game pages are
interactive Blazor Server, so each viewer holds a stateful SignalR circuit pinned to one
process. Capture holds long-lived websockets to the provider and writes to disk
continuously. The dataset is tiny (a 30-game season, four teams), so nothing here is a
scale problem; it is a *shape* problem — one workload wants a CDN, one wants sticky
sessions, one wants a durable filesystem and no restarts.

Traffic is unknown but bounded by reality: a first-season four-team league. The plausible
worst case is a burst — a link doing well somewhere — not sustained load.

The security framing was explicit and shaped as much of this as the performance framing. A
small fan site is a soft target: `wpblscores.com`, the other fan site in this niche, is
plausibly a hacked good-faith project. The stated goal was "don't become wpblscores.com".
There is one operator, no on-call rotation, and an archive of irreplaceable data on the box.

## Decision

**One DigitalOcean droplet** (`s-2vcpu-4gb`, `nyc3`) running the whole stack under **Docker
Compose**: Caddy, the web host, capture, and Postgres. Growth is a vertical resize, not a
re-architecture, until roughly the $96/mo rung.

**Cloudflare in front**, free tier, authoritative for the zone, proxied. It is not
decoration: the edge cache is the scaling story for reference pages, and the proxy layer is
the DDoS story for the origin.

> The edge-cache half of that sentence was aspirational when this was written, and stayed
> that way through cutover: measured over the first eight days live, 95% of HTML reached the
> edge as `dynamic` and was never cached (#48). ADR-0007 is what makes it true, and records
> why the obvious mechanism — purging on the data version — turned out to be unusable. The
> topology decided here is unaffected.

**TLS is Full (strict)** — a 15-year Cloudflare Origin CA certificate terminated by Caddy
on the box. The origin is never plaintext, and the certificate never needs renewing on a
box whose port 443 isn't reachable from the public internet.

That certificate could not exist until the nameservers moved, which made it the one part
of this topology that could not be built ahead of cutover. Cloudflare refuses to issue an Origin
CA certificate for a zone it has never activated, and a zone stays `pending` until it is
authoritative for the domain — reported as `1010: this zone is either not part of your
account`, which reads as an authorization failure convincingly enough to have cost two
sessions chasing token scopes. Until then the box serves a labelled self-signed stand-in,
and Full (strict) is left set against it deliberately: that makes the gap between the
switch and the real certificate a window where the site is *down* rather than one where it
is quietly served over TLS nobody verifies. #46 owned the ordering and executed it; the
window cost about thirteen minutes, most of it Cloudflare rather than the certificate
(`deploy/README.md`).

**Exactly one public port.** Caddy is the only container that publishes; web, capture, and
Postgres exist only on the compose network. The DO firewall admits 443 from Cloudflare's
ranges only, and there is no inbound 22 — the droplet joins the tailnet at first boot and
admin access is Tailscale SSH.

**All of it in Terraform in this repo** — droplet, firewall, bucket, scoped keys, a
dedicated DigitalOcean Project, and the Cloudflare zone — with its own state, so the whole
footprint is reviewable and destroyable as one unit.

**Deploys are CI-driven**: push to main builds the multi-target images, pushes to GHCR, and
runs compose pull/up over the tailnet using an ephemeral, ACL-scoped Tailscale key, so
GitHub holds no standing credential that works from anywhere. Rollback re-points the image
tag by naming an older **commit**: the image and the stack file it runs under are halves of
one deploy, and pinning only the tag would let them drift apart.

Operational detail that changes over time — sizes, the provisioning checklist, which
monitor watches what — lives in `README.md` § Infrastructure and in the Terraform itself.
This ADR does not.

## Considered options

**DigitalOcean App Platform**, instead of a droplet. Rejected on three counts, any one of
which would have been enough. It costs 2–3× for equivalent resources. It offers no sticky
sessions, which Blazor Server circuits require the moment there is more than one instance —
so the platform's own scaling story is the one thing we cannot use. And its filesystem is
ephemeral, which is disqualifying for a capture-first project: the archive is the crown
jewel and it lands on disk before anything parses it.

**DO DNS instead of Cloudflare**, keeping the whole stack at one provider. Rejected. This
was the closest call, because one-provider is genuinely simpler. But DO DNS is DNS only —
no edge cache, no proxy. Both of the things Cloudflare is here for (serving a cacheable
reference site from the edge, and absorbing a burst before it reaches a single 2-vCPU box)
would then have to be solved on the origin, which is precisely the box we are trying to
keep boring.

**Managed Postgres.** Rejected as insurance we already hold. The database is derivable:
every row in it is a replay away from the Archive, and the Archive is versioned, canonical,
and backed up twice. A nightly `pg_dump` to the bucket with a 14-day lifecycle turns
recovery into minutes rather than a full replay; managed PG would add cost and a second
network hop to protect data that is, uniquely here, not the irreplaceable part.

**A second droplet** splitting web from capture. Rejected for now: it doubles the cost and
the patch surface to solve a problem that the process boundary already solves within one
box (see ADR-0003). The isolation that matters is "a web deploy must not restart capture",
and separate containers with separate deploy triggers deliver that.

**Public SSH with key-only auth**, instead of tailnet-only admin. Rejected. Key-only SSH is
defensible, but it still means an internet-reachable service that has to stay patched, and
the whole security posture here rests on the claim "the public attack surface is exactly
one port". Tailscale makes that claim literally true.

**A secrets manager.** Rejected as ceremony at this scale: one box, one operator. Droplet
secrets live in a root-owned env file; CI secrets live in GitHub Actions. What matters more
than the store is the scoping — infrastructure tokens (DO, Cloudflare) exist only where
Terraform runs and never on the droplet, so a box compromise cannot mutate infrastructure.

**Heavier monitoring** — Prometheus/Grafana, log aggregation, an error-tracking SaaS.
Rejected until something proves noisy. The kit is an external uptime monitor on the public
URL, dead-man's-switch checks for capture and both nightly crons, and DO agent alerts on
disk and CPU.

## Consequences

**Single instance is now load-bearing, and quietly buys things.** Blazor circuits need no
sticky-session infrastructure, and the in-process ingest job needs no distributed
single-runner guard (ADR-0003). Both of those become real work on the day a second web
instance appears — which is the honest price of the vertical-scaling path, and is recorded
here so that day isn't a surprise.

**Cloudflare is in the trust path.** The origin firewall admits Cloudflare's ranges only,
so a Cloudflare outage is a site outage, and the edge sees plaintext of every response.
Both are accepted: the content is public statistics, and the alternative is a bare origin.

**The cutover was a nameserver switch, and the zone was inert until then.** Terraform held
proxied apex and `www` records against a zone the registrar did not yet point at, so `plan`
and `apply` were safe well before go-live. Since 2026-08-05 that safety is gone in the
ordinary way: the records are live, and an `apply` that changes one changes what the public
resolves.

**`user_data` is a one-shot.** Cloud-init reads it once at first boot, and DigitalOcean can
only "change" it by recreating the droplet — which would drop capture's live websocket. So
`droplet.tf` ignores changes to the bootstrap template, and edits to a running box are
applied by hand over the tailnet. The template must also stay pure ASCII: DO's metadata
transport mangles multi-byte UTF-8 and cloud-init responds by discarding the entire config
and booting an unconfigured box, silently. A `precondition` fails the plan instead.

**Recovery has no public back door.** No inbound 22 means a bootstrap failure that never
joins the tailnet leaves a genuinely unreachable box; the recovery is to fix the template
and replace the droplet, or to add a single-source firewall rule and remove it immediately.
This is the deliberate cost of the one-port claim.

**Infrastructure is validated operationally, not by tests.** Terraform, Compose, Caddy, CI,
and the crons get no automated coverage; they are validated by the provisioning checklist —
a restore test before DNS cutover, observed dead-man's-switch pings, and post-cutover
spot-checks. The restore test in particular is deliberate: a backup procedure that has
never been run is a hypothesis.

**The domain override is recorded, not forgotten.** `wpblstats.com` overrides the plan's
earlier caution against a confusingly-official name. Mitigations are the site principles
that already exist: a prominent unofficial disclaimer, no league marks, and no ad-farm
behavior. `docs/PLAN.md` carries the override so the docs and the deployment agree.

## Amended by ADR-0013 — 2026-11-15: the deploy path left GitHub

"Deploys are CI-driven" above, and "CI secrets live in GitHub Actions" under *A secrets
manager*, describe the arrangement from 2026-08-05 to 2026-11-15 and no longer hold.
Nothing runs on GitHub now ([ADR-0013](0013-ci-is-local-and-github-only-records-the-verdict.md)): `scripts/check.sh` runs the
suite and the archive gate on Homelab and posts the verdict as a commit status, and
`scripts/ship.sh` builds the image there from a commit on `main` that has a green verdict,
loads it onto the droplet with `docker save | ssh docker load`, and runs `deploy/deploy.sh
<sha>` as `deploy`. GHCR, the ephemeral `tag:ci` tailnet key, and the Actions secrets are
gone with it, so there is now no CI secret anywhere and still no registry credential on the
box.

What this ADR decided about deploys survives the move unchanged: a deploy names a
**commit**, not an image tag, so the image and the stack file stay halves of one deploy,
and rollback is the same command with an older commit. Capture is still outside the web
deploy and still installed by hand between games (`scripts/ship.sh --capture`). And
"infrastructure is validated operationally, not by tests" now covers less: the gate's
scripts are tested at the script boundary (`LocalCheckTests`, `ShipScriptTests`,
`MergeScriptTests`).
