# The canonical Archive. Droplet disk is a working copy and Homelab holds a
# pulled-down second copy; this bucket is the one that must survive.
#
# Versioning is enabled at creation and must stay that way. Turning it on later
# leaves every already-written object unversioned until it is next written,
# which on an append-only archive is never — so a late enable protects nothing
# that already exists.
resource "digitalocean_spaces_bucket" "archive" {
  name   = "wpbl-stats-archive"
  region = "nyc3"
  acl    = "private"

  versioning {
    enabled = true
  }

  lifecycle {
    prevent_destroy = true
  }
}

# A key per consumer, so that the blast radius of each one differs. All are
# scoped to this bucket alone: no key that lands on the droplet can see or
# touch the buckets in the sibling `digitalocean` repo.
resource "digitalocean_spaces_key" "capture" {
  name = "wpbl-capture-rw"

  grant {
    bucket     = digitalocean_spaces_bucket.archive.name
    permission = "readwrite"
  }
}

# Ingest is a replay of bytes that already exist, so it never needs to write. A
# compromised web process therefore cannot corrupt the Archive.
#
# "read" has to cover listing as well as getting: the archive store polls
# prefixes, so a get-only grant would leave ingest seeing an empty Archive
# rather than failing. DO documents the permission levels but not which S3
# actions each admits, so that was an assumption until #41 put it to the live
# key: ListObjectsV2 returns 200, PutObject returns AccessDenied. Both halves
# confirmed -- ingest can see the whole Archive and cannot touch any of it. The
# MinIO contract test models the grant ingest needs; it could never prove that
# DO grants it, which is why the live check was worth making.
resource "digitalocean_spaces_key" "ingest" {
  name = "wpbl-ingest-ro"

  grant {
    bucket     = digitalocean_spaces_bucket.archive.name
    permission = "read"
  }
}

# Homelab's nightly pull (#43). Read-only like ingest's, and separate from it on
# purpose: ADR-0003 promises the second copy is fetched with "credentials that
# exist only on Homelab", and a key the droplet also holds is not that. Nothing
# on the droplet can order the second copy to change, and rotating the droplet's
# key after a compromise there does not disturb the machine holding the backup.
resource "digitalocean_spaces_key" "homelab" {
  name = "wpbl-homelab-ro"

  grant {
    bucket     = digitalocean_spaces_bucket.archive.name
    permission = "read"
  }
}
