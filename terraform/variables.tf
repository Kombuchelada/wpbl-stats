variable "do_token" {
  description = "DigitalOcean API token (Control Panel → API → Tokens)."
  type        = string
  sensitive   = true
}

variable "spaces_access_key_id" {
  description = "Unrestricted DigitalOcean Spaces access key ID, used by the provider to manage buckets and scoped keys. Not the scoped keys this config issues."
  type        = string
  sensitive   = true
}

variable "spaces_secret_key" {
  description = "Unrestricted DigitalOcean Spaces secret key that pairs with spaces_access_key_id."
  type        = string
  sensitive   = true
}

variable "cloudflare_api_token" {
  description = "Cloudflare API token with Zone:Edit and DNS:Edit on the account."
  type        = string
  sensitive   = true
}

variable "cloudflare_account_id" {
  description = "Cloudflare account ID that owns the zone."
  type        = string
}

variable "ssh_key_name" {
  description = "Name of an existing DigitalOcean SSH key to install on the droplet. Public SSH is firewalled off, so this is a break-glass path for the DO console and a fallback if Tailscale SSH is unavailable."
  type        = string
}

variable "debug_ssh_source" {
  description = "Break-glass only: CIDRs temporarily allowed to reach port 22. Empty in normal operation, and it must be put back to empty once you are done — the whole security posture is that the tailnet is the only admin path. The admin key is installed for root, so opening this exposes direct key-based root, not the scoped deploy user. Exists because a droplet whose only way in is a boot script is undiagnosable when that script fails."
  type        = list(string)
  default     = []

  validation {
    condition     = alltrue([for cidr in var.debug_ssh_source : !endswith(cidr, "/0")])
    error_message = "debug_ssh_source must name specific hosts or networks. A /0 would publish root SSH to the internet, which is the one thing this configuration exists to prevent."
  }
}

variable "tailscale_auth_key" {
  description = "Tailscale pre-authentication key the droplet uses to join the tailnet at first boot. Use a one-off, tagged, non-reusable key. It reaches the droplet as user_data, which means it persists in cloud-init data and is readable from the metadata endpoint (169.254.169.254) by any process or container on the box — single-use is what keeps that from mattering, since a key already consumed cannot enrol anything else."
  type        = string
  sensitive   = true
}
