# The registrar was switched to this zone's nameservers on 2026-08-05 (#46) and the zone
# is active, so these records are live and every request to wpblstats.com resolves
# through them. Editing one changes what the public sees on the next TTL, not at the next
# cutover.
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

# Bing Webmaster Tools' ownership check for https://wpblstats.com/ (added
# 2026-12-21, so the site's crawl and search figures can be read alongside the
# Kombuchelada projects'). Bing looks for this CNAME once and then whenever it
# rechecks; removing it unverifies the site. Not proxied: Bing has to see the
# target, and nothing is served from this name.
resource "cloudflare_dns_record" "bing_site_verification" {
  zone_id = cloudflare_zone.wpblstats.id
  name    = "b50c8f7b01c1f9a0df6d97e1f82e4138.${cloudflare_zone.wpblstats.name}"
  type    = "CNAME"
  content = "verify.bing.com"
  proxied = false
  ttl     = 1
}
