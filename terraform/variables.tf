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
  description = "Break-glass only: CIDRs temporarily allowed to reach port 22. Empty in normal operation, and it must be put back to empty once you are done — the whole security posture is that the tailnet is the only admin path. Exists because a droplet whose only way in is a boot script is undiagnosable when that script fails."
  type        = list(string)
  default     = []
}

variable "tailscale_auth_key" {
  description = "Tailscale pre-authentication key the droplet uses to join the tailnet at first boot. Use a one-off, tagged, non-reusable key: it is consumed once and lives on in the droplet's cloud-init data."
  type        = string
  sensitive   = true
}
