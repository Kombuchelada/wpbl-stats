resource "digitalocean_droplet" "web" {
  name = "wpbl-stats"
  # 26.04 is available and its apt repos are ready; the boot failures that got
  # blamed on it were the UTF-8 problem the precondition below now catches, and
  # they reproduced identically here on 24.04. Staying on 24.04 only because
  # this is the release the working box was proven on. The bootstrap reads
  # VERSION_CODENAME at runtime, so moving to 26.04 is a one-word change.
  image  = "ubuntu-24-04-x64"
  size   = "s-2vcpu-4gb"
  region = "nyc3"
  # The DO agent, so the disk and CPU alerts have something to read.
  monitoring = true
  ssh_keys   = [data.digitalocean_ssh_key.admin.id]

  user_data = local.user_data

  lifecycle {
    # A single em dash in a comment cost four rebuilds. DigitalOcean's
    # ConfigDrive transport mangled the multi-byte UTF-8 into a bare 0x80,
    # cloud-init rejected the whole document as invalid YAML, and the box
    # booted with no configuration at all -- silently, looking healthy. Fail
    # the plan instead.
    precondition {
      condition     = can(regex("^[[:ascii:]]*$", local.user_data))
      error_message = "cloud-init.yaml.tftpl must be pure ASCII. Multi-byte UTF-8 does not survive DigitalOcean's metadata transport, and cloud-init discards the entire config rather than reporting an error."
    }
    # user_data is only ever read at first boot, and DigitalOcean can only
    # "change" it by recreating the droplet. This box holds capture's working
    # copy of the Archive and a live websocket, so an edit to the bootstrap
    # file must never turn into a silent destroy-and-create. Apply bootstrap
    # changes over the tailnet by hand.
    ignore_changes = [user_data]
  }
}

locals {
  user_data = templatefile("${path.module}/cloud-init.yaml.tftpl", {
    tailscale_auth_key = var.tailscale_auth_key
  })
}
