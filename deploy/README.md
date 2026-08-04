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

The repository is private, so the box needs an identity of its own before it can clone.
A **read-only deploy key** is the narrowest one available: it is scoped to this
repository alone, cannot push, and the private half is generated on the droplet and
never leaves it — so it is not a copy of anything that also opens another door.

```sh
ssh root@wpbl-stats

ssh-keygen -t ed25519 -N "" -C "wpbl-stats droplet deploy key" -f /root/.ssh/id_ed25519_deploy
cat /root/.ssh/id_ed25519_deploy.pub

cat >> /root/.ssh/config <<'EOF'
Host github.com
  IdentityFile /root/.ssh/id_ed25519_deploy
  IdentitiesOnly yes
EOF
ssh-keyscan -t ed25519 github.com >> /root/.ssh/known_hosts
```

Register that public key — **read-only**, which is the default and is the point — from
the machine holding `gh` credentials, then clone over SSH rather than HTTPS:

```sh
# on your own machine
gh repo deploy-key add <the .pub file> --title "wpbl-stats droplet (read-only)"

# back on the droplet
git clone git@github.com:Kombuchelada/wpbl-stats /opt/wpbl-stats

install -d -m 0700 /etc/wpbl /etc/wpbl/tls
install -m 0600 /dev/null /etc/wpbl/wpbl.env
```

Replacing the droplet means the old key is dead weight: `gh repo deploy-key list` and
`gh repo deploy-key delete <id>` retire it. The checkout does not go away when CI starts
publishing images (#42) — the box still reads `deploy/docker-compose.prod.yml` and the
`Caddyfile` from it.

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

**Before cutover there is no such certificate to install.** Cloudflare will not issue one
for a zone it has never activated, so `origin_certificate` does not exist as an output
until the nameservers move (#46) — see the README. Caddy will not start without a
certificate at all, so until then the box runs a self-signed stand-in, generated on the
droplet and labelled as one:

```sh
openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -nodes \
  -keyout /etc/wpbl/tls/origin.key -out /etc/wpbl/tls/origin.crt \
  -days 90 -subj "/CN=wpblstats.com" \
  -addext "subjectAltName=DNS:wpblstats.com,DNS:*.wpblstats.com"
chmod 0600 /etc/wpbl/tls/origin.key
```

The zone is already set to Full (strict), which will reject that stand-in — deliberately.
It means the window between the nameservers moving and the real certificate landing is a
window where the site is down rather than one where it is quietly served over
unverified TLS, and there is no traffic yet for that window to cost anything. Issuing
the certificate is the first thing that happens after activation, not an afterthought;
#46 sequences it. `/etc/wpbl/tls/STANDIN.README` on the box says the same thing to
whoever finds it there.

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

### The box holds no registry credential

The repository is private, so its GHCR package is too — and yet nothing on the droplet
can log in to GHCR. That is deliberate. CI already opens an SSH connection to deploy;
it carries its own `GITHUB_TOKEN` over that connection, logs in for the length of the
pull, and logs out. The token is minted per workflow run, scoped by `permissions:
packages: read`, and is void by the time the job ends, so the box never stores anything
that reaches GitHub. The alternative — a classic PAT with `read:packages`, since
fine-grained tokens cannot authenticate to GHCR at all — would mean an account-wide,
non-expiring package-read credential living on an internet-facing machine.

The cost is that **the droplet cannot fetch an image by itself**, and it is paid entirely
in incidents:

- **A rollback is one action only while the older image is still cached locally.** It
  normally is, because the previous deploy left it there. Run `docker image prune`
  without thinking and rollback becomes log-in-then-pull, at the worst possible moment.
  Check what is cached before pruning.
- **If GitHub Actions is broken, there is no automated path to production.** Deploying
  then means doing it by hand, from a machine that has credentials.

To supply that login by hand — once, to add the scope `gh` does not carry by default:

```sh
gh auth refresh -s read:packages
```

then, from your own machine, whenever the box genuinely needs to pull:

```sh
gh auth token | ssh deploy@wpbl-stats 'docker login ghcr.io -u Kombuchelada --password-stdin'
# ... pull, then:
ssh deploy@wpbl-stats 'docker logout ghcr.io'
```

Nothing persists on the droplet past that session. Your laptop is the break-glass path,
which is the same shape as everything else here: Tailscale SSH, the Terraform state, and
the env file all work that way.

### Deploys run as `deploy`, not root

CI authenticates as the `deploy` user (#42), which owns `/opt/wpbl-stats`, sits in the
`docker` group, and reads `/etc/wpbl/wpbl.env` through the `wpbl` group — the file stays
`0640 root:wpbl`. It cannot read `/etc/wpbl/tls`, so the origin private key is outside
the blast radius of a compromised deploy. The GitHub deploy key that clones the repo
lives in `/home/deploy/.ssh`, not root's.

Be clear-eyed about what that separation is worth: **membership of the `docker` group is
root-equivalent**, because anyone who can reach the daemon can mount the host filesystem
into a privileged container. `deploy` buys a distinct auditable identity, no direct root
login for CI, and no access to the origin key — not a boundary that contains a
compromised deploy. Closing that gap means a sudo-scoped wrapper around the exact compose
commands, tracked in #50.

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

# a WebSocket upgrade over the same path. NOT YET MEANINGFUL: the site registers
# AddRazorComponents() with no interactive server components, so /_blazor is not
# mapped and the honest answer is 404 -- which still proves Caddy proxied to web and
# web replied, but proves nothing about upgrades. Expect 101 only once interactive
# components land; until then a 404 is a pass and a 502 is the failure to watch for.
curl -sSi --http1.1 --resolve wpblstats.com:443:<cloudflare-edge-ip> \
  -H "Connection: Upgrade" -H "Upgrade: websocket" -H "Sec-WebSocket-Version: 13" \
  -H "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==" https://wpblstats.com/_blazor

# and the origin's own address, from a machine that is not Cloudflare: no answer at all
curl -sS --max-time 10 https://<droplet-ip>/
```

What those prove, and nothing less counts:

- the page renders **through** Cloudflare — `cf-ray` in the response headers, not just a 200;
- the origin certificate satisfies Full (strict), which a Full-but-not-strict zone would hide;
- the request reaches web through both proxy hops and web answers it (see the caveat above:
  that it is an *upgrade* is not yet what makes it pass, because there is nothing to upgrade to);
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
