output "droplet_ipv4" {
  description = "Public IPv4 of the droplet. Only Cloudflare's ranges can reach 443 on it, so a request straight to this address should time out — which is the point, and is one of the edge checks in deploy/README.md."
  value       = digitalocean_droplet.web.ipv4_address
}

output "archive_bucket" {
  description = "Name of the canonical Archive bucket."
  value       = digitalocean_spaces_bucket.archive.name
}

output "archive_region" {
  description = "Region of the canonical Archive bucket."
  value       = digitalocean_spaces_bucket.archive.region
}

output "archive_endpoint" {
  description = "S3 endpoint for the Archive bucket's region."
  value       = "https://${digitalocean_spaces_bucket.archive.endpoint}"
}

output "tailnet_hostname" {
  description = "Name the droplet registers under on the tailnet, which is how it is reached given there is no public SSH."
  value       = digitalocean_droplet.web.name
}

output "capture_spaces_access_key_id" {
  description = "Access key ID for the capture key (readwrite on the Archive bucket only)."
  value       = digitalocean_spaces_key.capture.access_key
  sensitive   = true
}

output "capture_spaces_secret_key" {
  description = "Secret key for the capture key."
  value       = digitalocean_spaces_key.capture.secret_key
  sensitive   = true
}

output "ingest_spaces_access_key_id" {
  description = "Access key ID for the ingest key (read-only on the Archive bucket only)."
  value       = digitalocean_spaces_key.ingest.access_key
  sensitive   = true
}

output "ingest_spaces_secret_key" {
  description = "Secret key for the ingest key."
  value       = digitalocean_spaces_key.ingest.secret_key
  sensitive   = true
}

output "homelab_spaces_access_key_id" {
  description = "Access key ID for Homelab's nightly pull (read-only on the Archive bucket only). Belongs on Homelab and nowhere else."
  value       = digitalocean_spaces_key.homelab.access_key
  sensitive   = true
}

output "homelab_spaces_secret_key" {
  description = "Secret key for Homelab's pull key."
  value       = digitalocean_spaces_key.homelab.secret_key
  sensitive   = true
}

output "origin_certificate" {
  description = "Origin CA certificate Caddy serves, for /etc/caddy/tls/origin.crt on the droplet."
  value       = cloudflare_origin_ca_certificate.origin.certificate
  sensitive   = true
}

output "origin_private_key" {
  description = "Private key for the origin certificate, for /etc/caddy/tls/origin.key on the droplet."
  value       = tls_private_key.origin.private_key_pem
  sensitive   = true
}

output "cloudflare_nameservers" {
  description = "Nameservers the registrar points at. Switched by hand at Namecheap on 2026-08-05 (#46); kept as an output because rebuilding the zone mints new ones."
  value       = cloudflare_zone.wpblstats.name_servers
}

output "cloudflare_zone_id" {
  description = "Zone ID, for the Cloudflare API and the Origin CA certificate."
  value       = cloudflare_zone.wpblstats.id
}
