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

  # The nightly pg_dump, and only the nightly pg_dump (#44). The prefix is the
  # whole safety argument for this block: the current versions under `rest/` and
  # `ws/` are the Archive and are kept forever, so a rule that reached them would
  # quietly delete the irreplaceable half of this project fourteen days at a
  # time. Nothing else in this configuration may add an unprefixed rule.
  #
  # A dump is worth days, not years: the Archive replays into a database from
  # scratch, so these exist to make recovery minutes rather than hours, and a
  # fortnight is long enough to notice that a restore is needed.
  lifecycle_rule {
    id      = "expire-backups"
    prefix  = "backups/"
    enabled = true

    expiration {
      days = 14
    }

    # The bucket is versioned, so `expiration` does not delete anything: it makes
    # the current version noncurrent behind a delete marker, and that copy is
    # still stored and still billed. This is the half that deletes, and it is one
    # day rather than fourteen on purpose — two fourteens in a row would mean a
    # dump lived 28 days while the rule, the script and the docs all said 14.
    #
    # What is left behind is one zero-byte delete marker per expired dump, which
    # nothing here reaps: clearing those needs a second rule carrying
    # `expired_object_delete_marker`, and S3 refuses to combine that with a day
    # count in the same rule. A few hundred zero-byte markers a year, invisible
    # to an ordinary listing, is not worth a second rule against this prefix.
    noncurrent_version_expiration {
      days = 1
    }
  }

  # `rest/` was write-once until #57, which changed that in two ways: capture no
  # longer files a snapshot byte-identical to the one before it in the same
  # series, and scripts/archive-dedup.sh deletes the repeats already here. On a
  # versioned bucket a delete deletes nothing — it hides the object behind a
  # delete marker and keeps paying for the copy — so without this rule the
  # cleanup would cost a delete marker per object and free nothing at all.
  #
  # Same shape and same seven days as the `ws/` rule below, and for the same
  # reason: a noncurrent version is the rollback if that one-off script ever
  # deletes something it should not have. No `expiration` block — the current
  # version of every object under `rest/` is the Archive and is kept forever.
  #
  # This block sits above the `ws/` rule because the ordering is load-bearing,
  # the same way the certificate hostnames are (README): `lifecycle_rule` is a
  # list the provider compares positionally against what the API returns, and
  # Spaces returns this rule before the `ws/` one. Declared the other way
  # round, every plan proposes swapping the two forever.
  lifecycle_rule {
    id      = "expire-rest-noncurrent"
    prefix  = "rest/"
    enabled = true

    noncurrent_version_expiration {
      days = 7
    }
  }

  # Capture re-syncs each `ws/<game>/<date>.jsonl` frame log every ten minutes
  # while a game is live, and S3 has no append: each re-sync writes the whole
  # grown file again, so a three-hour game leaves ~70 superseded copies of a log
  # that ends up tens of megabytes. Measured on 2026-08-14, ten days into the
  # season, `ws/` was 1.24 GiB current and 88.6 GiB across all versions — 98.5%
  # of the bucket was noncurrent copies of something we still hold (#47).
  #
  # No `expiration` block, deliberately. The current version of every frame log
  # is the Archive and is kept forever; this rule only reaps the copies that a
  # later write already superseded. `rest/` and `wp/` are untouched by it, and
  # were confirmed write-once before it landed — all-versions equals current on
  # both — so nothing here can reach an object that has no successor.
  #
  # Seven days rather than one because a noncurrent version is the only rollback
  # if capture ever writes a truncated current version over a good one: long
  # enough that a bad sync is noticed and recoverable, short enough that a
  # game's ~70 superseded copies do not outlive their usefulness.
  lifecycle_rule {
    id      = "expire-ws-noncurrent"
    prefix  = "ws/"
    enabled = true

    noncurrent_version_expiration {
      days = 7
    }
  }

  # Reaps what `expire-rest-noncurrent` leaves behind. S3 refuses
  # `expired_object_delete_marker` in the same rule as a day count, and unlike
  # the `backups/` prefix the markers here are one per deleted repeat — hundreds
  # of thousands of them, which is the object count this was all about.
  lifecycle_rule {
    id      = "reap-rest-delete-markers"
    prefix  = "rest/"
    enabled = true

    expiration {
      # Not an expiration of current versions: with this flag set, and no day
      # count, the rule removes a delete marker once it is the only thing left
      # of an object. Nothing that still has a current version is touched.
      expired_object_delete_marker = true
    }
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
