# The two alerts that catch the droplet dying slowly rather than suddenly (#44).
# Everything that fails *fast* is watched from outside — the uptime monitor on the
# public URL, and the dead-man's switches on capture and the nightly crons. These
# two are the inside view, and they exist because a filling disk kills capture and
# Postgres together, silently, and the first symptom is a missing game.
#
# The DO agent that feeds them is installed by `monitoring = true` on the droplet.
# Without it these alerts exist and never fire, which is the worst of both.

resource "digitalocean_monitor_alert" "disk" {
  # Capture's working copy grows all season and only ever shrinks by a sync that
  # deletes nothing. 80% is early enough to be a chore rather than an incident:
  # at 5,246 objects and a few gigabytes -- the bucket on 2026-08-05, with the
  # droplet at 8% of 77G -- the box has weeks of headroom left at this point,
  # not hours.
  description = "wpbl-stats: droplet disk above 80%"
  type        = "v1/insights/droplet/disk_utilization_percent"
  compare     = "GreaterThan"
  value       = 80
  window      = "5m"
  entities    = [tostring(digitalocean_droplet.web.id)]
  enabled     = true

  alerts {
    email = [var.alert_email]
  }
}

resource "digitalocean_monitor_alert" "cpu" {
  # Half an hour, not five minutes: a full Archive replay after a deploy pegs both
  # vCPUs for a long stretch and is entirely healthy, so a short window would
  # train the operator to ignore this one. What it is really for is the pathology
  # that does not end — a wedged loop, a runaway container, a box being used by
  # somebody else.
  description = "wpbl-stats: droplet CPU above 80% for half an hour"
  type        = "v1/insights/droplet/cpu"
  compare     = "GreaterThan"
  value       = 80
  window      = "30m"
  entities    = [tostring(digitalocean_droplet.web.id)]
  enabled     = true

  alerts {
    email = [var.alert_email]
  }
}
