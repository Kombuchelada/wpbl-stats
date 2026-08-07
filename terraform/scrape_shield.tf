# Scrape Shield: the edge's content-rewriting features, which are on by default and
# rewrite the HTML the origin served before the reader sees it.

# Email Address Obfuscation, off. It is on by default for every zone, and it was
# quietly rewriting the one contact route the site has (#71): the about page's plain
# `<a href="mailto:...">` was served to readers as a `/cdn-cgi/l/email-protection` link
# wrapping the literal text `[email protected]`, decoded back into an address by an
# injected script. With JavaScript that works and the address is copyable; without it,
# the address is not merely hidden but replaced by a placeholder and the link is dead.
#
# Every other page on this site renders server-side and reads fine with JavaScript off,
# so the address was the single exception -- and it is the exception on the page whose
# whole job is telling a reader how to report a wrong number.
#
# The obfuscation buys some resistance to address scrapers, which is worth less here
# than it looks: the address is an iCloud alias, so the remedy for a scraped inbox is
# to rotate it rather than to hide it.
#
# Applied 2026-08-07 (#71), and verified against the public hostname rather than the
# test suite, because the origin was serving the right markup all along.
#
# Deleting this resource does not put the setting back. `cloudflare_zone_setting` has no
# destroy -- the plan says so outright -- so removing the block only forgets that the
# zone was changed, leaving obfuscation off in the API with nothing in the repo saying
# why. Turning it back on means setting `value = "on"` here and applying that.
resource "cloudflare_zone_setting" "email_obfuscation" {
  zone_id    = cloudflare_zone.wpblstats.id
  setting_id = "email_obfuscation"
  value      = "off"
}
