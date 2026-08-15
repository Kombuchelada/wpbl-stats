# What watches what

Eight things can fail quietly enough that nobody would notice for days: the site, capture,
the nightly database dump, the nightly Archive pull, a game that has just stopped
reconciling, a game that will never reconcile, the disk, and the CPU. Each has exactly one
watcher, and every watcher but one is outside the thing it watches.

| Failure | Watched by | Alerts how |
| --- | --- | --- |
| The site is down | UptimeRobot, probing `https://wpblstats.com/health` every 5 minutes | Email from UptimeRobot |
| Capture died, wedged, or cannot sync | Dead-man's switch, pinged every sync cycle | healthchecks.io, on silence |
| The nightly `pg_dump` stopped running | Dead-man's switch, pinged on a verified upload | healthchecks.io, on silence |
| The nightly Archive pull to Homelab stopped | Dead-man's switch, pinged on a verified pull | healthchecks.io, on silence |
| A game has become quarantined | The ingestor, on the transition it already logs | healthchecks.io, **on the change only** — and [an investigation on Homelab](#a-quarantine-also-opens-an-investigation-on-homelab) |
| A game is still quarantined after its watch window closed | Dead-man's switch, pinged nightly by the reconciliation sweep | healthchecks.io, on silence **or on a finding** |
| The disk is filling | DO agent alert, >80% for 5m | Email from DigitalOcean |
| The CPU is pinned | DO agent alert, >80% for 30m | Email from DigitalOcean |

The fifth and sixth are the only ones that alert on something they *found* rather than only
on silence, and the fifth is also the only watcher inside the thing it watches. Each has
its own section below: [the quarantine
switch](#the-quarantine-switch-is-inside-the-thing-it-watches-on-purpose) and [the reconciliation
sweep](#the-reconciliation-sweep-has-something-to-say-too).

The two DO alerts are Terraform's ([`terraform/monitoring.tf`](../terraform/monitoring.tf))
and are live. They go to the DigitalOcean account's own email, because the API refuses any
address it has not verified — changing where they land means verifying that address at
DigitalOcean first, then `TF_VAR_alert_email`.

## Why healthchecks.io, and why the uptime monitor is somewhere else

The deciding argument for healthchecks.io was not its free tier but that it is open
source and self-hostable. This is a watcher for a system meant to run unattended for
years, and every free tier eventually gets squeezed; if the hosted one changes terms, the
ping URLs are the only thing a move touches. The free tier being sufficient (five checks
against a limit of twenty) is convenience, not the reason.

The rest of the shortlist, for whoever revisits this: **Dead Man's Snitch** is the closest
in spirit but its free tier is one snitch, so every check past the first is paid from day
one. **Cronitor**
is a good product with no self-host escape hatch and a `?state=` convention that would mean
editing the scripts to gain nothing. **Uptime Kuma** self-hosted on Homelab is ruled out on
principle, not price: a watcher must live outside the thing it watches, and Homelab watching
Homelab's own nightly pull means one power cut takes out the job and the thing that would
have reported it.

**The uptime monitor is deliberately on a different vendor**, and this is the part that
looks like an oversight and is not. Better Stack and UptimeRobot both do heartbeats *and*
inbound probing, so one account could hold all eight watchers — and then that vendor's
outage, or a lost login, blinds every watcher at once, silently, which is the precise
failure this whole file exists to prevent. Split across two, a vendor failure degrades
coverage instead of removing it. Consolidating them later would be a downgrade wearing the
costume of a tidy-up.

## Why silence is the alert

Every job here is unattended and nightly, and the failure that matters is not "it threw an
error" — that is loud and self-healing on the next run — but "it stopped running". A cron
that never fires, a container that never came back after a reboot, a machine that was
switched off: none of those produce an error anywhere. So each job reports *in* when it
has verifiably done its work, and the absence of that report is what pages a human.

That is also why the scripts ping success only after verifying: a `pg_dump` that produced
an unreadable file, or a pull that transferred nothing it could check, is a job that has
not done its work, and it stays quiet.

## The quarantine switch is inside the thing it watches, on purpose

`Monitoring__QuarantineSwitchUrl` in `/etc/wpbl/wpbl.env`, switch **wpbl quarantine**,
pinged by `BoxscoreIngestor` in the web process (issue #103). It breaks the rule stated at
the top of this file, and the exception is narrow enough to be worth stating precisely.

The rule exists because a watcher inside the thing it watches cannot report that thing
dying — a dead process pings nothing, and nobody hears the silence. That is a rule about
detecting **silence**, and silence here is already covered twice over: capture's dead-man's
switch notices a stalled feed within fifteen minutes, and the 05:00 sweep notices an ingest
that has stopped producing. This switch only ever has something to *say*. There is nothing
it could be moved outside to hear better, because the fact it reports — a game crossing
from reconciling to not — exists nowhere but in the ingestor that just computed it. A
watcher outside would have to poll the database for a state and would then face exactly the
problem the next paragraph solves.

**It reports the transition, not the state.** A final game is re-ingested hourly for
`Capture__ReconciliationDays`; a switch pinged on the state would mail a few hundred times
about one game, which is how an alert gets filtered. So it pings on the change, in either
direction — a game entering quarantine turns the switch red, a game reconciling turns it
green — and the body of the ping names every game currently holding lines back, with its
cause and its links. Not just the one that changed: with two quarantined and one lifting,
the switch stays red and has to say which game it is still red about.

**The second game is the trap, and the re-arm is the answer.** healthchecks.io notifies on
a change of *status*, not on a ping — so a second `/fail` while the check is already down
mails nobody. Taken naively, that means one game quarantining on Monday silences every game
that quarantines after it: the ping body would name them and nobody would ever receive the
body. So when the web process sees a game join a set that already had one in it, the switch
is **re-armed** — pinged green, then immediately red again — which costs a pair of emails
and makes the second game as loud as the first. The green one says in its body that nothing
was resolved, so the pair reads as one event rather than as a switch that flapped. A set
that only shrinks re-pings `/fail` plainly: still red, nothing new to say.

Re-arming needs to know whether a game is *new*, which is a question only the running
process can answer, so it is remembered in memory and never re-armed from a cold start.
That is deliberate: it keeps a deploy during a live quarantine silent, at the cost of one
case — a game quarantining while the web process is down, alongside another that was
already quarantined, arrives without its own email. The nightly sweep is the backstop for
that, and the site's footer never stopped counting.

**The startup sync, and why the drain is silent.** A process that came up to a quarantine
it never saw arrive would otherwise never report it, so the ingest job states the current
state once, the moment its first drain finishes — and retries it each poll until it lands,
because a sync lost to a blip during container start would leave the switch green over a
real quarantine for the life of the process. The drain itself reports nothing: a rebuilt
droplet replays the whole Archive, and every game that ever failed to reconcile would
transition in — and often back out — as its snapshots went by. One ping at the end says the
same thing without the storm.

**This is not a health signal, and must not become one.** A quarantined game does not mean
the site is unhealthy: it is up, serving correctly, and `/quarantine` is a working page
about it. Wiring that state into `/health` would make UptimeRobot mail "the site is down"
for a condition that usually heals itself within hours, without naming the game — see [the
section on `/health`](#the-uptime-monitor-probes-health-not-) for why that endpoint stays
shallow.

## A quarantine also opens an investigation on Homelab

`scripts/quarantine-watch.sh`, run by a **systemd user timer** on Homelab every five
minutes (issue #105). It is the only thing on this page that reads a switch rather than
pinging one, and the only one whose output is not an email.

The gap it closes: the switch above says a game has been quarantined within seconds, into
an inbox, and the finding then sits there until somebody sits down at the repo. Roughly
half of all causes are this site's own parser defects, so the useful next step is nearly
always the same — read the cause, look at the game's snapshots, work out whose fault it is,
write it up. So the same event now opens a Claude Code session on Homelab that has the
repo, the local Archive and `gh`, told to investigate from the cause classification, file
an issue with what it finds, and push a notification to the phone.

**Nothing in the polling path is a language model, and that is the design.** The timer runs
deterministic shell: read the check, diff against a local state file, launch or don't. The
obvious alternative — a session that wakes up and decides for itself whether anything
happened — spends tokens on every quiet poll all season, and can talk itself into a finding
on a day there is nothing to find. All the judgement is in the session it launches.

**It polls because there is no inbound path.** The droplet pings outward only and Homelab
is behind a home router; the droplet is on the tailnet and could call in, but that adds a
listener and an open port for an event that is already durably recorded, with its body, at
healthchecks.io. A few minutes of latency is nothing here — the provider revises
play-by-play for days, and a game often reconciles by itself within hours.

**The read needs the read-*write* key.** healthchecks.io's read-only keys can list checks
but cannot fetch a ping's logged body, and the body is the only place the game ids and
their causes appear. So this uses `HEALTHCHECKSIO_RW_API_KEY` from Homelab's `.env` — the
key this page already documents for auditing the checks — and there is no lower-privilege
key that would do. It reads `/api/v3/checks/`, `/api/v3/checks/<uuid>/pings/` and
`/api/v3/checks/<uuid>/pings/<n>/body`, and nothing else; it never pings, and never writes.

**What counts as new.** Every ping body states the *whole* set of games holding lines back,
so a poll reads the latest ping, diffs that set against the one it last saw, and acts only
on games that have appeared. Four consequences, each deliberate:

- A game that stays quarantined across polls is investigated **once**, not every five
  minutes.
- A game that reconciled and later fell out again **is** investigated again. The dedupe is
  scoped to one spell of quarantine rather than to the game for ever, because a game that
  healed and re-broke is a different finding, and usually a more interesting one.
- A game that quarantined *and recovered* while Homelab was asleep is **never**
  investigated. Self-healing is the normal case here, and an investigation into a condition
  that no longer exists is the same noise this page refuses everywhere else. The condition
  is what gets investigated, not the history. (The timer is monotonic rather than
  `OnCalendar=`, so `Persistent=` would not apply to it even if it were set — the
  catch-up it asks for is the catch-up nothing here wants.)
- The **first run records and launches nothing.** Without that, installing the timer on a
  day two games are quarantined opens two sessions about conditions already known, and a
  droplet rebuild replaying the whole Archive could open a dozen.

**The re-arm is the trap.** When a game joins a set that already had one in it the switch
pings green and then immediately red again, so a poll landing in that gap sees an empty set
— and taken at face value would drop every known game and re-launch them all seconds later.
The green half says "Nothing has been resolved" in its body, and the poller skips any poll
that lands on it. There is a test for exactly this
(`tests/WpblStats.Tests/QuarantineWatchTests.cs`), which runs the script for real against a
stand-in API.

**More than `QUARANTINE_WATCH_MAX` new games at once (default 3) get one session between
them**, not one each. A parser regression can take the whole slate, and a dozen sessions
investigating the same defect on one laptop is both expensive and blind to the one thing
that matters — that they have it in common.

**The session is interactive, and that is a constraint rather than a preference.** Plain
`claude -p` does not support Remote Control, and the `PushNotification` tool only reaches
the phone over a live Remote Control connection — a headless session would notify Homelab's
desktop, where nobody is sitting, and the feature would look like it worked. So the
launcher is
`tmux new-session -d -s quarantine-<game> "claude --remote-control '<prompt>'"`: it starts
working immediately, holds the connection, and is still there to be steered from the phone
when the notification is tapped. `tmux pipe-pane` keeps the transcript under
`~/.local/state/wpbl-stats/quarantine-sessions/`, because an interactive session has no
stdout to redirect and the run would otherwise be invisible to anyone who was not watching.

### Standing it up

```sh
./scripts/quarantine-watch.sh install    # writes the user units, enables the timer
./scripts/quarantine-watch.sh status     # timer, state file, open investigations
DRY_RUN=1 ./scripts/quarantine-watch.sh  # one poll that launches nothing
./scripts/quarantine-watch.sh remove
```

`install` copies `deploy/systemd/wpbl-quarantine-watch.{service,timer}` into
`~/.config/systemd/user`, substituting this checkout's path. It needs only
`HEALTHCHECKSIO_RW_API_KEY` in Homelab's `.env`, which is already there.

Two things in the service unit that look like clutter and are not. `KillMode=process`,
because a `Type=oneshot` unit's cgroup is torn down when `ExecStart` returns and a tmux
server started by the poll would be inside it — the investigation would be killed seconds
after being launched. And an explicit `PATH` including `%h/.local/bin`, because a systemd
user manager's environment need not have it, and that is where `claude` lives.

**Deliberately no `loginctl enable-linger`.** The session it launches uses your Claude Code
credentials, your tmux and your home directory, and on Homelab that home is an encrypted
mount that only exists while you are logged in. A poll while logged out would have nothing
to launch into. Missing a window costs nothing: the switch's record is durable and the
first poll after login reads the current set.

### Two things this has not been proved on yet

Both are the kind of belief this page exists to refuse, and both need a person:

1. **Unattended permissions (#133).** The launched session must not stall on a permission
   prompt with nobody at the keyboard — it would look identical to a session thinking, and
   the failure would be total while everything watching it stayed green. The allowlist it
   needs (`gh issue create`, reading the Archive, `PushNotification`) has not been pinned
   down; `QUARANTINE_WATCH_CLAUDE_ARGS` exists so the flags can be changed without editing
   the script.
2. **The push notification itself (#134).** That `PushNotification` reaches the phone from a
   session launched this way — Remote Control connected, nobody watching the session — is
   verified against the documentation and not yet against a phone. Until somebody has seen
   it buzz, this is a watcher nobody has seen fire, which is the standard the capture switch
   and the uptime monitor were both held to above. #134 carries the drill; it wants #133
   done first, since a session that stalls on a prompt never gets as far as notifying.

## The reconciliation sweep has something to say too

`scripts/reconciliation-check.sh`, 05:00 UTC nightly from root's crontab on the droplet,
switch **wpbl reconciliation**. It is the second watcher with a finding to report, and
like the first the exception is narrow enough to be worth stating precisely.

A quarantined game is not an emergency. The provider revises play-by-play for days after a
game is final, so a game that fails to reconcile tonight often reconciles by itself — the
2026-08-07 game healed its own missing-id defect within hours of being caught by it. That
is why the switch above reports the transition and clears itself when the game reconciles,
and why neither watcher pages anybody: a self-healing condition that mails once and then
says so when it heals is a notification, and one that mails until a human intervenes is the
mistake the access-log section below refuses to make. Quarantine is also *reported* on the
site itself — the footer of every page carries a count linking to `/quarantine`.

What is worth an alert is the terminal case. Capture stops listening to a game
`Capture__ReconciliationDays` after it completes, and once it has, no correction the
provider ever publishes will be captured. A game still quarantined at that moment is not
waiting for anything: its lines are permanently absent from every season total, and the
only remaining repair is a parser change made against snapshots already in the Archive.
Nothing errors when that happens and nothing stops running — the site just quietly holds a
game back forever — so silence is not a sufficient alarm here, and the sweep pings `/fail`
on a finding as well as on a failure. The ping body names the games, and healthchecks.io
quotes it in the notification.

**`RECONCILIATION_DAYS` in `/etc/wpbl/reconciliation.env` must match the *running*
capture's `Capture__ReconciliationDays`** — the sweep is asserting a fact about when
capture stopped, and if the two disagree it alerts about games still being watched, or
alerts late about games already past saving. Two settings rather than one because the sweep
must not need capture's credentials to read a number out of `capture.env`.

Both are **12** as of 2026-08-09, set in one pass: capture deployed onto `sha-5b60661`,
whose image default is 12, and this file moved 5 → 12 immediately after (#77).

**The trap is that CI never deploys capture**, so the source default and the running one
drift apart silently — for a day they were 12 and 5. Do not read the window off
`CaptureOptions.ReconciliationDays` in the working tree. Read the running image from
`docker ps` on the droplet, then read the default at *that* commit. Any future hand-deploy
of capture must re-check this file in the same pass.

Verify it behaviourally rather than by tag: after a deploy, `docker compose -p wpbl-capture
logs` lists every game capture holds a socket on, with its intent. Games past the old bound
appearing as `capturing (Reconciliation)` is the window actually being longer — that is how
the 12 was confirmed, with three games six-plus days final back under watch.

## The nightly access-log pull has no switch, and that is the point

`scripts/access-log-pull.sh` is another unattended job and it is deliberately absent from
the table above. The switches exist for work that cannot be redone, cannot be seen, or
needs a person: a missed
`pg_dump` is a night with no backup, a missed Archive pull is a night the only second copy
did not happen. A missed log pull is neither — the droplet is still holding those lines
for 30 days and tomorrow's run collects them. One more alert that fires for something
self-healing is how people learn to ignore the ones that matter.

The reasoning has a tripwire: it holds only while the droplet's retention comfortably
exceeds the gap a silent failure could leave. Shorten `roll_keep_for` in
`deploy/Caddyfile` and this job needs a switch. See [`ANALYTICS.md`](ANALYTICS.md).

## The uptime monitor probes `/health`, not `/`

Cloudflare sits in front of the origin, and a monitor asking for the front page can be
answered from the edge cache long after the droplet has stopped existing — the exact
failure the monitor is for, invisible to the monitor. `/health` is a short-circuited
endpoint the web host answers directly; it is not a cacheable static asset, so a response
to it means the origin answered.

Deliberately shallow: it says this process is up and serving, and nothing about the data
behind it. Depth here would tie "restart the container" to "the Archive is quiet", and the
Archive being quiet at 4am is normal, not broken.

**Today that reasoning is insurance rather than load-bearing, and it is worth knowing
which.** The zone caches static assets but not HTML — `/` comes back `cf-cache-status:
DYNAMIC`, `always_online` is off — so with the origin stopped, `/` returns 502 just as
`/health` does, and a monitor on the front page would currently have caught the outage
too. What the drill did show is that the edge genuinely outlives the origin: with web
stopped, `/css/tokens.*.css` still answered `200` with `cf-cache-status: HIT` while both
`/` and `/health` were 502. The moment anyone adds a cache rule for HTML or turns on
Always Online, that same mechanism covers the front page and a monitor on `/` goes blind.
So `/health` costs nothing and stops a future caching change from silently disabling the
watcher — but do not read a green front page today as evidence the edge is masking
anything.

## The capture switch, proved by killing it

An alert nobody has seen fire is a belief, not a watcher, so this one was proved by
inducing the failure rather than by reasoning about it (#45). The drill, and it is
re-runnable at any hour with no game on:

```sh
ssh -n root@wpbl-stats-1 'docker kill wpbl-capture-capture-1'
# then watch the check; it has 5 minutes of period and 10 of grace to sit through
curl -fsS -H "X-Api-Key: $HEALTHCHECKSIO_RW_API_KEY" https://healthchecks.io/api/v3/checks/
```

What it established, first time through (2026-08-05): capture pinged on its first sync
cycle and the check left `new` for `up`; the process was killed at 02:58:55 UTC; the check
entered `grace` at 03:03:55 and went **`down` at 03:13:55** — 15 minutes, exactly period
plus grace — and the "is DOWN" email arrived. Capture was restarted at 03:14:50, the check
was back `up` 9 seconds later on the first sync cycle, and the "is UP" email arrived too.
Both halves matter: an alert that never clears is one people learn to ignore.

So the alert's honest latency is **up to 15 minutes**, and that is the floor for a check
pinged every 60 seconds: the grace is what keeps one missed ping — a blip on the box's
network, a slow sync — from paging a human. Shortening it trades false alarms for minutes.

**The finding worth keeping is what the kill did to the container.** Capture runs
`restart: unless-stopped`, which reads like "docker will bring it back". It did not:
the container sat at `Exited (137)` with `RestartCount=0` until a human restarted it,
because the daemon treats a `docker kill` as an operator's instruction rather than a
crash. So the restart policy covers a process that falls over on its own and covers
nothing else — not a kill, not a box that came back from a reboot without capture, not a
container someone stopped and forgot. Every one of those is silence, and silence is what
the switch is for.

## The archive-pull switch, proved by firing for real

The other two were proved by inducing the failure. This one went off on its own, on its
very first cron run (2026-08-05, 04:30 PT), and what it caught was worth catching — just
not what it appeared to be.

The alert was real and the copy was fine. `archive-pull.sh` verified by asking that
Homelab hold **every object in the bucket**, checked after the copy finished. But capture
appends a `rest/games` object every 60 seconds, permanently, and a copy-and-verify pass
over 5,000-odd objects takes longer than 60 seconds. So the bucket always grew between the
copy and the check, all three attempts failed on objects minutes old, and the job pinged
`/fail` over a copy with nothing wrong with it. The retry loop was chasing a target moving
faster than it could run.

The fix was to the *claim*, not the copy: a run now verifies that everything the bucket
held **when the run began** is present and matches by checksum, with the cutoff pinned
before the first attempt so retries re-verify the same promise instead of a fresh one.
Objects born mid-run are the next night's; the Archive is append-only, so deferring them
loses nothing.

Two things that fix had to get right, both of which nearly bit:

- **A check with nothing in scope passes.** rclone reports `0 differences found`, prints no
  matching-files line, and exits 0 — identical, to the caller, to a verified copy. A cutoff
  that excluded the whole Archive would therefore verify nothing and ping success. So the
  run now counts what the check actually covered and fails unless it covers the whole
  bucket-as-of-start.
- **Absolute times need the trailing `Z`.** Without it rclone reads them in the box's local
  zone, and on Homelab that is seven hours of silently wrong scope — which would land in
  the vacuous-pass trap above rather than erroring.

The scoped check is sound because rclone stamps a downloaded file with the source object's
own modtime, so the cutoff partitions both sides identically; verified against the live
bucket rather than assumed.

Worth knowing for later: the verification is the slow half, it scales with the *number* of
objects rather than their bytes, and it is on course to outgrow this check's grace within
the season. The checksum pass re-hashes every local file, and off Homelab's cold spinning
disk that measured **~15 minutes for 5,862 objects** — about 155 ms each, seek-bound — on
an otherwise idle machine (2026-08-05). Extrapolated linearly, the 2-hour grace is reached
somewhere near 45,000 objects, which at capture's steady 1,440 objects a day is roughly a
month away.

The failure that arrives with it is not a broken backup but a healthy pull that finishes
*after* the switch has already paged, which is the kind of alert people learn to ignore.
Watch the elapsed time in `pull.log` as the season fills the bucket, and re-measure on an
idle disk rather than trusting this extrapolation — the first two timings taken while
other work touched the same disk were both wrong, in both directions. Shrinking what gets
archived is the lever with the better payoff, since it cuts the object count and the bytes
together: #57.

**That lever was pulled on 2026-08-14 (#57), so the month-away figure above is now the
wrong shape of estimate.** Capture no longer files a `rest/` snapshot byte-identical to
the one before it in the same series, and the steady 1,440-a-day floor goes with it: the
schedule contributed 1,439 objects on the day it was measured and would now contribute
six. What is left grows with how much actually happens, not with how often we ask — so
re-measure the rate against the bucket rather than extrapolating from the old one, and
expect the grace to be further off than a month rather than nearer.

## The uptime monitor, proved by stopping the origin

Same rule as the capture switch: an alert nobody has seen fire is a belief. The drill, at
cutover (#46, 2026-08-05), and re-runnable at any hour with no game on:

```sh
ssh -n root@wpbl-stats-1 'cd /opt/wpbl-stats && docker compose --env-file /etc/wpbl/wpbl.env \
  -f deploy/docker-compose.prod.yml stop web'
# watch, then bring it back with `up -d web`
curl -sS -X POST https://api.uptimerobot.com/v2/getMonitors \
  -d "api_key=$UPTIMEROBOT_API_KEY" -d format=json -d monitors=<id> -d logs=1
```

Web was stopped at 05:52:32 UTC; UptimeRobot logged **down at 05:57:56 with `502 Bad
Gateway`** — 5m24s, which is a 5-minute interval plus the check that had just passed. Web
was restarted at 05:58:10 and the monitor logged **up at 06:03:00 with `200 OK`**, 4m50s
later. **Both emails arrived.** Both halves matter: an alert that never clears is one
people learn to ignore.

Delivery is the half only an inbox can confirm, and it is worth confirming rather than
inferring, because the API is misleading here: the alert contact reports `status: 1`,
which in UptimeRobot's own documentation for alert contacts means *paused*. It is not —
it alerted twice. Do not go fixing that field.

So the site's honest alert latency is **up to about 10 minutes** — one interval to miss a
check, plus however long ago the last passing check was. That is the floor for a 5-minute
interval, and it is a deliberate trade: this site's outages cost a stale page, not money,
and a shorter interval buys minutes at the cost of alarms on every transient blip.

Two things the drill also established, both worth keeping:

- **A web outage does not touch capture.** `wpbl-capture-capture-1` kept running and kept
  pinging its own check straight through (last ping 05:53:47, mid-outage). That is
  ADR-0003's separation working rather than being asserted.
- **Nothing else went red.** The database and Caddy stayed healthy, so the origin's
  failure was scoped to the container that failed — which is why `/health` being shallow is
  the right depth. It answered the only question anyone needed at 05:57.

## Capture's wedged socket heals itself instead of alerting

There is one failure a dead-man's switch structurally cannot see: a socket that is **open
but silent** during a live game. Cycles complete, syncs succeed, the switch pings happily,
and nothing is being recorded.

Capture handles that itself — after `Capture:SilenceSeconds` (default 600) without a frame
it treats the socket as dead and reconnects, leaving an `error` line in the frame log so
the gap is stated rather than inferred. It is bounded by `Capture:MaxSilentReconnects`
(default 3) because "capture believes this game is live" can be wrong, and a finished game
that reads as live must not be reconnected forever; a single frame buys the bound back.

No alert fires for it, on purpose: a reconnect fixes the problem, and paging a human at
9pm during a rain delay does not. Both numbers are guesses against a feed with limited
observed quiet stretches — the real game days in #52 are the evidence that should tune them.

Expect quiet sockets in the logs for a few days after every game finishes, and don't read
them as wedges: a final game is watched for `Capture:ReconciliationDays` (default 12) for
its late TrackMan burst (#68), where silence is the normal state rather than a symptom.
Those captures log as `capturing (Reconciliation)`, and the same silence bound applies —
a few reconnects prove the socket is real, then capture settles in to wait.

## The two accounts a human had to create

Six of the eight watchers needed an account before they were anything but code — four
dead-man's switches and the quarantine switch on healthchecks.io, and the uptime monitor
on UptimeRobot — and neither
service can be signed up for unattended. Both accounts now exist; what follows is what each
one holds, and how to check it is still what it should be.

### The four dead-man's switches and the quarantine switch (#44)

Nothing here waits on the site being public. A dead-man's switch is an **outbound** ping
from the machine doing the work, so it needs no public DNS, no open port and no reachable
origin — which is why Homelab, behind a home router with no public address, can be watched
at all. The uptime monitor below is the opposite direction, which is why it could not be
created until the site was public.

1. **healthchecks.io** — the account exists, and so do five checks. Four are wired and
   reporting. The fifth, *wpbl quarantine*, exists and has been proved reachable, but is
   **not wired to production yet**: the code that pings it landed with #103 and does
   nothing until `Monitoring__QuarantineSwitchUrl` is set on the droplet.
   - *wpbl capture* — ✅ wired, period 5 minutes, grace 10 minutes.
     `Capture__HeartbeatUrl` in `/etc/wpbl/capture.env` on the droplet. Capture pings
     after every sync cycle (60s), so this is the fastest alert in the system, which is
     right: it is the irreplaceable half.
     **This one does not recover on its own if the working copy failed a write** (#86):
     a failed *sync* is retried and the check goes green again by itself, but a failed
     *write* latches capture unhealthy for the life of the process, so the check stays
     red until capture is restarted (`deploy/capture.sh` on the droplet). A green check
     after a write failure would mean one writer succeeding had covered for another
     failing, which is the thing this switch exists to refuse.
   - *wpbl pg-backup* — ✅ wired, cron `0 3 * * *` **UTC**, grace 2 hours.
     `PG_BACKUP_HEALTHCHECK_URL` in `/etc/wpbl/backup.env` on the droplet.
   - *wpbl archive-pull* — ✅ wired, cron `30 4 * * *` **America/Los_Angeles**, grace 2
     hours (a verified pull took about a minute at 4,400 objects; the bucket held 5,246 on
     2026-08-05 and grows all
     season). `ARCHIVE_PULL_HEALTHCHECK_URL` in Homelab's `.env`, above the tf-sync
     managed block so a `tf-sync.sh` run does not clobber it.
   - *wpbl reconciliation* — ✅ wired, cron `0 5 * * *` **UTC**, grace 2 hours.
     `RECONCILIATION_HEALTHCHECK_URL` in `/etc/wpbl/reconciliation.env` on the droplet.
     Unlike the three above it also pings `/fail` on a *finding* — see
     [its section](#the-reconciliation-sweep-has-something-to-say-too).
     It was created paused, because a check with no cron behind it goes down two hours
     after its first missed slot and alerts about nothing; the first real ping un-paused
     it, which is the pattern to repeat for any switch created before its job exists.
   - *wpbl quarantine* — ✅ created, ⏳ **not wired yet**, and the odd one out in every
     respect. **Silence from it must never alert**: it is pinged only when a game enters
     or leaves quarantine, plus once when the web process finishes its startup drain, so
     weeks of nothing is the normal state of a site where everything reconciles.
     healthchecks.io always carries a schedule, so its period *and* grace are both set to
     the maximum the API accepts — 31536000 seconds, a year — rather than trying to switch
     the schedule off. The alert has to come from the ping and never from the gap between
     pings, which is the inverse of every other check on this page; do not "tidy" that
     period down. Wire it with `Monitoring__QuarantineSwitchUrl` in `/etc/wpbl/wpbl.env`
     (root-owned, so this is a root step, not a `deploy` one) and restart web. **Wire it
     only once the code is deployed** — before that there is nothing to ping it, and the
     check sits harmlessly in `new`. The first ping is then the startup sync, seconds
     after the restart. The whole path was proved end to end before that: a web container
     run against the dev database with the real ping URL sent the startup sync, and
     healthchecks.io recorded it with the body `No quarantined games.` intact, so a
     `/fail` body naming games will be quoted in the notification. See [its
     section](#the-quarantine-switch-is-inside-the-thing-it-watches-on-purpose).

   **Each check's timezone must match the box its cron runs on**, which is not the same
   box twice: the droplet is UTC, Homelab is `America/Los_Angeles`. A nightly check set to
   the wrong zone is off by the offset every single night — comfortably outside a 2-hour
   grace, so it does not degrade, it just alerts daily about a job that ran fine.

   Prefer a cron expression to a plain period for the two nightly jobs. A period slides to
   wherever the last ping landed, so re-running a job by hand at noon quietly moves the
   alarm to noon; a cron expression knows when the job is actually due.

   All three scripts ping `/start` first and `/fail` on failure, so a check shows duration
   and distinguishes "failed" from "never ran". An unwired one logs `no dead-man's switch
   configured — nothing is watching this job` on every run, which is the honest thing for
   it to say.

   Ping URLs are capability URLs — anyone holding one can ping or fail the check. They
   live in the 0600 env files with the other secrets, never in the repository.

   **A check that has never been pinged never alerts.** It sits in `new` indefinitely and
   looks untroubled, because healthchecks.io has no idea yet what its normal looks like.
   So "the check isn't red" is not evidence a newly wired job is watched — only the first
   successful ping moves a check into a state where silence means something. That trap was
   #45's to clear, and it is cleared: all three checks have pinged at least once.

   Checks can be inspected without the dashboard: `HEALTHCHECKSIO_RW_API_KEY` in Homelab's
   `.env` reaches the management API, which is the quickest way to audit that each check's
   schedule and timezone still match the crontab on the box it watches.

   ```
   set -a; . .env; set +a
   curl -fsS -H "X-Api-Key: $HEALTHCHECKSIO_RW_API_KEY" https://healthchecks.io/api/v3/checks/
   ```

   That key has a second reader now: `scripts/quarantine-watch.sh` polls the *wpbl
   quarantine* check through the same API and launches an investigation into anything new
   — see [its section](#a-quarantine-also-opens-an-investigation-on-homelab). Rotating the
   key therefore stops that too, silently, since a poller with a rejected key looks exactly
   like a season in which nothing goes wrong. It fails loudly on a key that cannot see the
   check, which is what makes the difference visible in `journalctl --user`.

   The key is read-**write**, and the verb to be careful with is not delete but **pause**:
   a paused check goes quiet exactly the way a healthy one does, so pausing one silently
   removes a watcher without turning anything red. If a check is ever found paused, that
   is a finding, not a state to resume past.

### The uptime monitor (#46)

2. **UptimeRobot**, free tier, one HTTP monitor named *wpblstats.com origin health* on
   `https://wpblstats.com/health` at a 5-minute interval, alerting to email. It could not
   be created before cutover: it probes the site from outside, and before the nameservers
   moved that hostname resolved to nothing at all, so the monitor would have paged
   continuously about a site that was never supposed to be up yet. Creating it paused, to
   be un-paused later, would have been worse — a paused alert is one nobody misses.

   Inspect it without the dashboard using `UPTIMEROBOT_API_KEY` in Homelab's `.env` (the
   account's **main** key; monitor-specific keys cannot create or edit monitors):

   ```
   set -a; . .env; set +a
   curl -sS -X POST https://api.uptimerobot.com/v2/getMonitors \
     -d "api_key=$UPTIMEROBOT_API_KEY" -d format=json -d alert_contacts=1
   ```

   Two fields are worth auditing rather than assuming. `url` must still end in `/health` —
   a monitor on `/` is the one this file argues against, and it is also the default anyone
   creating it in the UI will get. And `alert_contacts` must be non-empty: a monitor with
   no contact attached goes red on the dashboard and tells nobody, which is the same
   failure as a paused healthchecks.io check wearing different clothes.

   UptimeRobot asks with `HEAD` and falls back to `GET` when that is refused, so a wall of
   `405`s from the monitor in the zone's error breakdown is not an outage and never was —
   the monitor stays green through it. `/health` answers both methods since #59, which is
   what collapses the paired HEAD/GET back into one request per check.
