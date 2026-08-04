resource "digitalocean_droplet" "web" {
  name   = "wpbl-stats"
  image  = "ubuntu-24-04-x64"
  size   = "s-2vcpu-4gb"
  region = "nyc3"
  # The DO agent, so the disk and CPU alerts have something to read.
  monitoring = true
  ssh_keys   = [data.digitalocean_ssh_key.admin.id]

  user_data = templatefile("${path.module}/cloud-init.yaml.tftpl", {
    tailscale_auth_key = var.tailscale_auth_key
  })

  lifecycle {
    # user_data is only ever read at first boot, and DigitalOcean can only
    # "change" it by recreating the droplet. This box holds capture's working
    # copy of the Archive and a live websocket, so an edit to the bootstrap
    # file must never turn into a silent destroy-and-create. Apply bootstrap
    # changes over the tailnet by hand.
    ignore_changes = [user_data]
  }
}
