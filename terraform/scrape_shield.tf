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

# The managed robots.txt, displaced rather than turned off -- and deliberately, which is
# why it is written down here rather than only discovered later.
#
# This zone was serving a Cloudflare-injected /robots.txt: 1,248 bytes of Content Signals
# Policy boilerplate that was entirely comments -- no `User-agent`, no `Allow`, no
# `Disallow`, and no `Sitemap` line. A legal preamble with no operative clause, chosen by
# nobody in this repo, standing in for a file the origin 404'd 20-30 times a day. The same
# shape of problem as the obfuscation above (#71): a Cloudflare default silently deciding
# what the outside world saw.
#
# The remedy is not a setting. Cloudflare injects that file only while the origin has none,
# so the origin now answers /robots.txt itself (Program.cs, #97) -- reviewable and tested
# like any other route, carrying the `Sitemap:` line and the crawler position #97 decided.
# Ours returning 200 is what displaces theirs. There is no Terraform resource here to
# match, only this note.
#
# So the check on the day is against the public hostname, not the origin and not the test
# suite (#71) -- and it has to discriminate three outcomes, not two, because ours can also
# be *appended to* rather than replaced:
#
#   curl -s https://wpblstats.com/robots.txt | tee /tmp/robots.txt
#   grep -c '^Content-Signal:' /tmp/robots.txt      # must be 1
#   grep -ci 'content signals policy' /tmp/robots.txt   # must be 0 -- their boilerplate
#
# One `Content-Signal:` and no boilerplate is ours winning. Zero of ours and the
# boilerplate present is theirs still winning, despite the origin's 200. Two
# `Content-Signal:` lines is the append case, which leaves what a crawler honours
# ambiguous and is the outcome worth catching. Either of the latter two means looking at
# the zone's AI Crawl Control settings.
#
# The origin is a separate check and worth making, because the origin's 404s are the
# measured symptom this fixes and the edge can hide them either way: the path should stop
# appearing among the 404s in Caddy's access log (deploy/ANALYTICS.md).
