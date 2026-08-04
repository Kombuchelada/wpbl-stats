terraform {
  required_version = ">= 1.15"

  # Own workspace, separate from the sibling `digitalocean` repo's
  # `your-tfc-org/your-tfc-org`. Execution mode is Local — set in the TFC UI, not
  # here; see the README.
  cloud {
    organization = "your-tfc-org"
    workspaces {
      name = "wpbl-stats"
    }
  }

  required_providers {
    digitalocean = {
      source  = "digitalocean/digitalocean"
      version = "~> 2.72"
    }
    cloudflare = {
      source  = "cloudflare/cloudflare"
      version = "~> 5.0"
    }
    # Key and CSR for the Origin CA certificate; see tls.tf.
    tls = {
      source  = "hashicorp/tls"
      version = "~> 4.0"
    }
  }
}
