data "cloudflare_ip_ranges" "cloudflare" {}

# The public attack surface is exactly one port, and even that one is only
# reachable from Cloudflare's edge — so a request that skips the CDN never
# arrives. Admin access is the tailnet: there is no inbound 22 rule at all.
resource "digitalocean_firewall" "web" {
  name        = "wpbl-stats-web"
  droplet_ids = [digitalocean_droplet.web.id]

  inbound_rule {
    protocol   = "tcp"
    port_range = "443"
    source_addresses = concat(
      data.cloudflare_ip_ranges.cloudflare.ipv4_cidrs,
      data.cloudflare_ip_ranges.cloudflare.ipv6_cidrs,
    )
  }

  # Absent unless debug_ssh_source is non-empty. See that variable — this is a
  # break-glass hatch, not part of the normal posture.
  dynamic "inbound_rule" {
    for_each = length(var.debug_ssh_source) > 0 ? [1] : []
    content {
      protocol         = "tcp"
      port_range       = "22"
      source_addresses = var.debug_ssh_source
    }
  }

  # No inbound rule for Tailscale's 41641: DO firewalls are stateful, so peers
  # still negotiate direct paths off the outbound rules, and opening it would
  # make the public surface two ports instead of one.
  outbound_rule {
    protocol              = "tcp"
    port_range            = "1-65535"
    destination_addresses = ["0.0.0.0/0", "::/0"]
  }

  outbound_rule {
    protocol              = "udp"
    port_range            = "1-65535"
    destination_addresses = ["0.0.0.0/0", "::/0"]
  }

  outbound_rule {
    protocol              = "icmp"
    destination_addresses = ["0.0.0.0/0", "::/0"]
  }
}
