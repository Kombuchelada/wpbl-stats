resource "digitalocean_project" "wpbl_stats" {
  name        = "wpbl-stats"
  description = "wpblstats.com: the droplet serving the site and the canonical Archive bucket."
  purpose     = "Web Application"
  environment = "Production"

  resources = [
    digitalocean_droplet.web.urn,
    digitalocean_spaces_bucket.archive.urn,
  ]
}
