# The zone is created here but the registrar's nameservers are NOT switched
# yet — that is the cutover step. Until then this zone is inert: it holds the
# right records, and nothing on the internet resolves through it.
resource "cloudflare_zone" "wpblstats" {
  account = {
    id = var.cloudflare_account_id
  }
  name = "wpblstats.com"
  type = "full"
}

# Proxied, so the origin IP is never published and every request lands on
# Cloudflare's edge first — which is also what makes the firewall's
# Cloudflare-only 443 rule a complete answer rather than a partial one.
resource "cloudflare_dns_record" "apex" {
  zone_id = cloudflare_zone.wpblstats.id
  name    = cloudflare_zone.wpblstats.name
  type    = "A"
  content = digitalocean_droplet.web.ipv4_address
  proxied = true
  ttl     = 1
}

resource "cloudflare_dns_record" "www" {
  zone_id = cloudflare_zone.wpblstats.id
  name    = "www.${cloudflare_zone.wpblstats.name}"
  type    = "CNAME"
  content = cloudflare_zone.wpblstats.name
  proxied = true
  ttl     = 1
}
