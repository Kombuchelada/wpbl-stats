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

# Two keys, not one, so that the blast radius of each container differs. Both
# are scoped to this bucket alone: no key that lands on the droplet can see or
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
