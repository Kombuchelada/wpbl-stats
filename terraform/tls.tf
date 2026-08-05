# Origin TLS: a Cloudflare Origin CA certificate that Caddy terminates, with the zone
# set to Full (strict) so the edge actually verifies it. Full (not strict) would accept
# any certificate the origin presented, which is the mode that quietly turns
# origin-to-edge TLS into decoration.
#
# The certificate is only trusted by Cloudflare's edge, which is the point: nothing else
# is allowed to reach the origin anyway (the firewall admits 443 from Cloudflare's ranges
# alone), so a public CA and its 90-day renewal treadmill would buy nothing.
#
# The private key is generated here and therefore lives in Terraform state, alongside the
# Spaces secrets already there. That is the same trust boundary -- TFC state, one
# operator -- and the blast radius is small: an Origin CA certificate is worthless without
# a request path through Cloudflare, and re-issuing one is a `terraform apply`.

# The names the certificate is good for, stated once: the CSR and the issued certificate
# have to cover exactly the same set, and Caddy serves one file for both site blocks.
locals {
  origin_hostnames = [
    cloudflare_zone.wpblstats.name,
    "*.${cloudflare_zone.wpblstats.name}",
  ]

  # The same two names, in the order Cloudflare's API returns them -- wildcard first.
  #
  # This is not tidiness. `hostnames` on the certificate resource is a list, not a set, so
  # the provider compares it positionally against what the API reports. Declared in any
  # other order, every `terraform plan` reads as `hostnames # forces replacement` and
  # every `apply` destroys and reissues a perfectly good certificate -- including a
  # routine apply during unrelated work. The reissue also revokes the certificate
  # installed on the droplet, so the site serves 526 from that moment until someone
  # notices and copies the new one across by hand.
  #
  # Verify with `terraform plan` after touching either list: the right answer is
  # "No changes", and anything mentioning the certificate is this bug coming back.
  origin_hostnames_api_order = [
    "*.${cloudflare_zone.wpblstats.name}",
    cloudflare_zone.wpblstats.name,
  ]
}

resource "tls_private_key" "origin" {
  algorithm   = "ECDSA"
  ecdsa_curve = "P256"
}

resource "tls_cert_request" "origin" {
  private_key_pem = tls_private_key.origin.private_key_pem

  subject {
    common_name = cloudflare_zone.wpblstats.name
  }

  dns_names = local.origin_hostnames
}

# Applied 2026-08-05, immediately after the zone went active (#46); valid until 2041, so
# it should not need touching again. It could not have been applied any earlier, and that
# is the thing to remember if this zone is ever rebuilt: Cloudflare will not issue an
# origin certificate for a zone it has never activated, and the zone stays `pending` until
# it is authoritative for the domain -- so this is the one piece of the stack that is
# genuinely impossible to build ahead of cutover, rather than merely awkward.
#
# It fails as `1010: Failed to validate requested hostname ...: This zone is either not
# part of your account, or you do not have access to it`, which is an activation state
# wearing an authorization error's clothes. Two sessions read it as a credential problem
# and went looking for wider token scopes and then for the (deprecated) Origin CA Key.
# The tell is that the zone-settings resources below apply fine with the same token: the
# credential can plainly edit the zone. Check `status` on the zone before believing any
# story about permissions:
#
#   curl -sS -H "Authorization: Bearer $TF_VAR_cloudflare_api_token" \
#     https://api.cloudflare.com/client/v4/zones/<zone-id> | jq .result.status
resource "cloudflare_origin_ca_certificate" "origin" {
  csr          = tls_cert_request.origin.cert_request_pem
  request_type = "origin-ecc"

  hostnames = local.origin_hostnames_api_order

  # 5475 days, the API's longest option: fifteen years. Certificate rotation is not a
  # thing this project should be reminded about, and a compromised origin key is
  # remediated by re-issuing rather than by having chosen a shorter validity.
  requested_validity = 5475
}

# Full (strict), set while the zone was still inert so the mode was right before the first
# request rather than after. It is now live and load-bearing: it is what makes the edge
# actually verify the origin certificate, and dropping it to Full-not-strict would turn
# origin-to-edge TLS into decoration without anything going red.
resource "cloudflare_zone_setting" "ssl" {
  zone_id    = cloudflare_zone.wpblstats.id
  setting_id = "ssl"
  value      = "strict"
}

# The origin has no port 80 at all -- the firewall admits 443 only -- so plain-HTTP
# visitors are redirected at the edge or not at all.
resource "cloudflare_zone_setting" "always_use_https" {
  zone_id    = cloudflare_zone.wpblstats.id
  setting_id = "always_use_https"
  value      = "on"
}

resource "cloudflare_zone_setting" "min_tls_version" {
  zone_id    = cloudflare_zone.wpblstats.id
  setting_id = "min_tls_version"
  value      = "1.2"
}
