# Bringing the droplet up

Everything the site needs to serve `https://wpblstats.com` from the droplet: the stack
file, Caddy's config, and the template for the box's root-owned secrets. Why the topology
looks like this is [ADR-0002](../docs/adr/0002-one-droplet-under-compose-behind-cloudflare.md);
what follows is the procedure.

| File | What it is |
| --- | --- |
| `docker-compose.prod.yml` | The stack: Caddy, web, Postgres. The only published port is Caddy's 443. |
| `Caddyfile` | TLS termination with the Origin CA certificate, and the reverse proxy to web. |
| `wpbl.env.example` | Template for `/etc/wpbl/wpbl.env` — the box's secrets, filled in by hand. |

Admin access is Tailscale SSH; there is no public port 22. The droplet answers as
`wpbl-stats` on the tailnet.

## Once, per box

```sh
ssh root@wpbl-stats

git clone https://github.com/Kombuchelada/wpbl-stats /opt/wpbl-stats

install -d -m 0700 /etc/wpbl /etc/wpbl/tls
install -m 0600 /dev/null /etc/wpbl/wpbl.env
```

Fill `/etc/wpbl/wpbl.env` in from `wpbl.env.example`, reading the values off
`terraform output` on the machine Terraform runs on. That copy is a human step on
purpose: no DigitalOcean, Cloudflare or Terraform Cloud token ever lands on the droplet,
so a compromise of the box cannot reach the infrastructure that built it.

Then the origin certificate, which Caddy serves and Cloudflare's edge verifies:

```sh
# on the Terraform machine
terraform -chdir=terraform output -raw origin_certificate  # → /etc/wpbl/tls/origin.crt
terraform -chdir=terraform output -raw origin_private_key  # → /etc/wpbl/tls/origin.key

# on the droplet
chmod 0600 /etc/wpbl/tls/origin.key
```

## Every deploy

```sh
cd /opt/wpbl-stats && git pull
docker compose --env-file /etc/wpbl/wpbl.env -f deploy/docker-compose.prod.yml up -d --build
```

`--env-file` is load-bearing and is not the same thing as the `env_file:` inside the
stack file: the flag feeds `${...}` substitution (Postgres' password and the web host's
connection string), the key inside puts variables into the web container. Leave the flag
off and compose refuses to start rather than quietly building a stack whose database
password and connection string disagree.

`--build` belongs to *this* phase only — building on the box is how it runs until CI
publishes images to GHCR (#42). Once `WPBL_WEB_IMAGE` names a published tag, drop
`--build` and use `pull`, or the local build will overwrite that tag with something that
never passed CI:

```sh
docker compose --env-file /etc/wpbl/wpbl.env -f deploy/docker-compose.prod.yml pull web
docker compose --env-file /etc/wpbl/wpbl.env -f deploy/docker-compose.prod.yml up -d
```

A rollback is then editing `WPBL_WEB_IMAGE` to the previous tag and running those two
lines again.

Capture is not in this stack file. It is restarted deliberately, at an hour with no game
on ([ADR-0003](../docs/adr/0003-capture-ingest-boundary-and-a-canonical-bucket.md)), and
it arrives with the side-by-side validation in #45.

## Verifying it, before the nameservers move

The zone is inert until cutover (#46), so the edge is tested with a hosts override rather
than with DNS. On your own machine, resolve the public hostname to Cloudflare rather than
to the origin — `dig wpblstats.com @alberto.ns.cloudflare.com` gives the edge addresses
the zone would hand out:

```sh
# the schedule page, which is the site's front page, through the edge
curl -sSi --resolve wpblstats.com:443:<cloudflare-edge-ip> https://wpblstats.com/ | head -20

# a WebSocket upgrade over the same path: 101 Switching Protocols, not 502
curl -sSi --http1.1 --resolve wpblstats.com:443:<cloudflare-edge-ip> \
  -H "Connection: Upgrade" -H "Upgrade: websocket" -H "Sec-WebSocket-Version: 13" \
  -H "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==" https://wpblstats.com/_blazor

# and the origin's own address, from a machine that is not Cloudflare: no answer at all
curl -sS --max-time 10 https://<droplet-ip>/
```

What those prove, and nothing less counts:

- the page renders **through** Cloudflare — `cf-ray` in the response headers, not just a 200;
- the origin certificate satisfies Full (strict), which a Full-but-not-strict zone would hide;
- the WebSocket upgrade survives both proxy hops, so Blazor circuits will when live pages land;
- the direct-to-origin request times out, because the firewall admits Cloudflare's ranges alone.

## Reboot

```sh
reboot
# then, once it answers again
docker compose --env-file /etc/wpbl/wpbl.env -f deploy/docker-compose.prod.yml ps
```

Every service is `restart: unless-stopped` with a healthcheck, so the stack should come
back without being asked. Docker's own service is enabled by the packaging; if the stack
does not return, that is the first thing to check.
