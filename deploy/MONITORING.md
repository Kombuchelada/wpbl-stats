# What watches what

Twelve things can fail quietly enough that nobody would notice for days: the site, capture,
the nightly database dump, the nightly Archive pull, a game that has just started
disagreeing on our account, a game that will never reconcile, a game this site may be
misreading, the investigation a quarantine opens, the disk, the CPU, the nightly push
of everything Homelab-only to the Vault, and the nightly pull of Cloudflare's edge
analytics. Each has exactly one watcher, and every watcher
but two is outside the thing it watches.

| Failure | Watched by | Alerts how |
| --- | --- | --- |
| The site is down | UptimeRobot, probing `https://wpblstats.com/health` every 5 minutes | Email from UptimeRobot |
| Capture died, wedged, or cannot sync | Dead-man's switch, pinged every sync cycle | healthchecks.io, on silence |
| The nightly `pg_dump` stopped running | Dead-man's switch, pinged on a verified upload | healthchecks.io, on silence |
| The nightly Archive pull to Homelab stopped | Dead-man's switch, pinged on a verified pull | healthchecks.io, on silence |
| A game has started disagreeing for a reason that may be this site's | The ingestor, on the transition it already logs | healthchecks.io, **on the change only** — and [an investigation on Homelab](#a-quarantine-also-opens-an-investigation-on-homelab) |
| A game is still quarantined after its watch window closed | Dead-man's switch, pinged nightly by the reconciliation sweep | healthchecks.io, on silence **or on a finding** |
| This site may be misreading a game, and nothing has established that it is | Dead-man's switch on **its own check**, pinged nightly by the same sweep | healthchecks.io, on silence **or on a finding** |
| The investigation a quarantine opened is stuck, or never started | Claude Code's `Notification` hook inside the session, and the poller that launches it | healthchecks.io, **on a finding only** |
| The disk is filling | DO agent alert, >80% for 5m | Email from DigitalOcean |
| The CPU is pinned | DO agent alert, >80% for 30m | Email from DigitalOcean |
| The nightly Vault push stopped, or stopped verifying | Dead-man's switch, pinged on a passing `cryptcheck` | healthchecks.io, on silence |
| The nightly edge-analytics pull to Homelab stopped | Dead-man's switch, pinged on a verified pull | healthchecks.io, on **three** nights' silence — see [why](#the-edge-analytics-switch-waits-for-three-misses) |

The fifth through eighth are the only ones that alert on something they *found* rather
than only on silence, and the fifth and eighth are the two that watch from inside. Each
has its own section below: [the quarantine
switch](#the-quarantine-switch-is-inside-the-thing-it-watches-on-purpose), [the reconciliation
sweep](#the-reconciliation-sweep-has-two-findings-and-two-switches), and [the investigation a
quarantine opens](#a-quarantine-also-opens-an-investigation-on-homelab), which carries its
own watcher because nothing outside it can tell a stalled session from a thinking one.

Rows six and seven are one script and two checks, which is the only place on this page
where a watcher is split. That is deliberate and the reasoning is in the sweep's section:
they report opposite things, and a `/fail` against a check that is already down mails
nobody.

The last two rows are deliberately at the bottom rather than beside the Archive pull they
resemble: the ordinals above count from the top, and every one of them would move if a
row were inserted in the middle. Both are the same shape as that pull — an unattended
nightly copy whose only failure mode is silence — and each has its own section below: [the
Vault push](#the-vault-push-pings-on-a-verified-copy-not-a-finished-one) and [the
edge-analytics switch's three-miss grace](#the-edge-analytics-switch-waits-for-three-misses).
Anything added here goes at the bottom too, for the same reason.

The two DO alerts are Terraform's ([`terraform/monitoring.tf`](../terraform/monitoring.tf))
and are live. They go to the DigitalOcean account's own email, because the API refuses any
address it has not verified — changing where they land means verifying that address at
DigitalOcean first, then `TF_VAR_alert_email`.

## Why healthchecks.io, and why the uptime monitor is somewhere else

The deciding argument for healthchecks.io was not its free tier but that it is open
source and self-hostable. This is a watcher for a system meant to run unattended for
years, and every free tier eventually gets squeezed; if the hosted one changes terms, the
ping URLs are the only thing a move touches. The free tier being sufficient (nine checks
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
inbound probing, so one account could hold all nine watchers — and then that vendor's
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

**What it is red about, since ADR-0011.** Not every game that disagrees: only one whose
disagreement `QuarantineCauses` does *not* lay at the league's own feed —
`QuarantineCauses.MayBeThisSites`, which is this site's attributed shapes plus the
unattributed ones (issue #171). The reason is that the transition it fires on no longer
withholds anything. A game whose play-by-play the league published broken now publishes the
league's figures for the lines involved, `/quarantine` names it and explains it, and there
is nothing an email at midnight or a session on Homelab could establish that the classifier
has not already said — `dtksss0az7dpa97f` and `mksw641s8uwrx6vp` are both that shape and
both permanent. What is left is the half that may be ours: a parser defect blocks the
release gate and is fixed by a commit here, and an unattributed shape is precisely the
question the investigation exists to answer. So the switch's threshold is now the same
question the archive gate and the sweep's second switch ask, and the three answers differ
only in what they do about it — block a release, open an investigation, tell somebody at
05:00.

The site's own disclosure did not narrow with it. The footer of every page still counts
every game publishing the league's figures, feed defects included, and links to the page
that lists them. What changed is what is worth waking somebody for, not what a reader is
told.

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

**This is not a health signal, and must not become one.** A game the switch names does not
mean the site is unhealthy: it is up, serving correctly, publishing the league's figures
for the lines involved, and `/quarantine` is a working page about it. Wiring that state
into `/health` would make UptimeRobot mail "the site is down" for a condition that usually
heals itself within hours, without naming the game — see [the
section on `/health`](#the-uptime-monitor-probes-health-not-) for why that endpoint stays
shallow.

## A quarantine also opens an investigation on Homelab

`scripts/quarantine-watch.sh`, run by a **systemd user timer** on Homelab every five
minutes (issue #105). It is the only thing on this page that reads a switch rather than
pinging one, and the only one whose output is not an email.

The gap it closes: the switch above says a game has started disagreeing on our account
within seconds, into an inbox, and the finding then sits there until somebody sits down at
the repo. Roughly half of all causes are this site's own parser defects, so the useful next
step is nearly always the same — read the cause, look at the game's snapshots, work out
whose fault it is, write it up. Since the switch stopped naming the feed's own defects
(#171) every session it opens is about a question that is genuinely open, which is what the
session is good at; nothing about this script changed, because it investigates whatever the
switch names. So the same event now opens a Claude Code session on Homelab that has the
repo, the second copy of the Archive (freshly pulled, see below) and `gh`, told to
investigate from the cause classification, file an issue with what it finds, and push a
notification to the phone.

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

**A poll with something to investigate pulls the Archive first.** The nightly pull runs at
04:30 and a game quarantines within minutes of being ingested, usually the same evening —
so at the moment a session is launched, the one game it is about is the one game the second
copy has never held. That made the Archive half of an investigation structurally
unavailable for every game newer than the last nightly, which is the half that separates
"our parser misread the bytes" from "the provider sent something new" (#148 §1). So
`quarantine-watch.sh` runs the whole of `scripts/archive-pull.sh` before it launches. It is
minutes of latency on an alert that was not going to be read for hours, and the full pull is
cheap enough since the Aug-14 migration that no scoped variant is needed. Three details,
each of which would be a quiet failure if it went the other way:

- **It does not ping `ARCHIVE_PULL_HEALTHCHECK_URL`** — the watcher empties it for the run.
  That switch watches the *nightly*, and a success ping from here would hold it green
  through a nightly that had stopped running, which is the believed-in-but-dead second copy
  the switch exists to catch.
- **A pull that does not finish cleanly does not stop the launch.** The copy lands even when
  the verification errors, and an investigation against a nearly-current Archive beats none.
- **A pull already running is waited for, not raced.** `archive-pull.sh` refuses a
  concurrent run outright (exit 1, "a previous pull is still running"), so the watcher waits
  on the same lock for up to `QUARANTINE_WATCH_PULL_WAIT` seconds and then takes its turn;
  if it is still held it launches anyway, because a pull is happening either way.

`TimeoutStartSec` on the service unit is sized for this — 40 minutes, well above the
script's own `flock -w` and `timeout` bounds — because a unit killed partway through a pull
is a session that never launches. The five-minute timer simply does not fire while a poll is
still running.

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

### What that session is allowed to do, and what happens when it asks for more

A session launched with nobody at the keyboard has a failure mode nothing else on this page
has: it can *stop and wait*. A permission prompt in an unattended session looks exactly like
a session thinking — tmux alive, transcript stopped mid-sentence, no notification ever sent
— so the feature can be completely dead while every part of it anyone watches stays green.
Two things answer that, and they are deliberately not the same thing (#133).

**A tight allowlist, not a permission mode.** `deploy/claude/quarantine-investigation.settings.json`,
passed to the launch with `--settings`, grants exactly what an investigation needs:

- reading this checkout, and reading the second copy of the Archive under
  `$WPBL_DATA_ROOT/backups/wpbl-archive/archive` — **not** the checkout's own `./archive`, which
  froze when `capture.py` stopped on 2026-08-14 and therefore holds nothing for any game
  worth investigating (#148 §1);
- `ls`, `git ls-files` and `git grep`, which are how it finds anything (see below);
- `gh issue create` and `gh issue comment`, plus the read-only `gh` verbs the [issue-tracker
  conventions](../docs/agents/issue-tracker.md) ask for;
- fetching `wpblstats.com` itself, so the site's own rendering of the game can be compared
  with the snapshot behind it;
- reading and writing scratch files under `/tmp`;
- `PushNotification`.

**Every absolute path in that file starts `//`, and the second slash is load-bearing.** A
single leading slash is read as relative to the settings file's own directory, so
`Read($WPBL_DATA_ROOT/...)` grants `deploy/claude$WPBL_DATA_ROOT/...` — a rule that looks exactly like
the one meant and denies the Archive. `/$WPBL_DATA_ROOT/...` and `//tmp/...` are the real thing.

**`/tmp` is granted by `Edit`, and that is not an oversight.** The last step of every
session writes the issue body to `/tmp` and passes it as `--body-file`, so a permission
prompt there is a finding that never gets filed — worth knowing exactly what holds it up
(#148 §6). Claude Code matches every file-writing tool against `Edit(path)` rules; a
`Write(path)` rule is not consulted at all, and adding one makes it say so at launch:
"Write(//tmp/**) is not matched by file permission checks — only Edit(path) rules are. Use
Edit(//tmp/**) instead". So `Edit(//tmp/**)` is the grant that covers the `Write` tool, and
the explicit `Write` rule that would look reassuring here is refused by the harness.

And it refuses, explicitly rather than by omission: reading `.env`, **any** edit inside the
checkout, and `curl`/`wget`. The blunt alternative — `--permission-mode bypassPermissions`,
one flag instead of a file — would hand all of that to an unattended session on the machine
that holds the second copy of the Archive and the credentials that reach the bucket, the
droplet and healthchecks.io. The mode is pinned to `default` in the same file, because
`--settings` outranks user settings and a machine-wide `auto` set for somebody's own
interactive work would otherwise quietly grant everything this file spends its time
withholding.

**There is deliberately no `jq`, and no other shell file reader.** A `Read` deny rule binds
Claude's own file tools and the shell commands Claude Code recognises as file readers — `cat`,
`head`, `sed` — and nothing else, so one allowed general-purpose reader is a way round the
`.env` deny and back out through `gh issue create`, which posts in public. That is not a
theoretical shape: this session reads provider JSON and site HTML, which is untrusted input
by construction. An investigation that genuinely needs a shell is an alert, and a decision
for a person.

**So how it finds anything is three things, and `Grep` is not one of them.** This page and
the prompt both used to say the Archive was read "with `Read` and `Grep`". It is not, and it
never was: **this Claude Code build ships no `Grep` tool and no `Glob` tool at all** — probed
directly on 2026-08-18 by asking a session started with this very settings file to list its
own tools, and reported from inside the 2026-08-16 investigation before that (#148 §2). A
settings file cannot grant a tool the binary does not have. What the session actually has:

- **`Read`, by path**, for the contents of any file in the checkout or the Archive.
- **`ls`**, for what is in a directory. It is the missing `Glob`, and it is safe in the sense
  that matters here: it names files and never opens one. Without it the Archive grant is
  close to useless, because a snapshot's filename is a capture timestamp nobody can guess.
- **`git ls-files` and `git grep`**, for the source tree. `git ls-files '*GameDerivation*'`
  is the whole of what the 2026-08-16 investigation could not do: it spent sixteen guesses
  failing to find the class it was sent to reason about, gave up, and reconstructed the
  finding from the issue tracker instead.

**One caveat on `git grep`, and it is not a small one.** #148 §2 argued for it on the
grounds that it "sees only tracked files" and so refuses `.env` *structurally* — a stronger
guarantee than the deny rule. **That is not true of `Bash(git grep:*)` as granted.**
`git grep --no-index -- .env` searches untracked files and prints their contents, and
`git grep -O<cmd>` / `--open-files-in-pager=<cmd>` runs a command of its choosing; Claude
Code does not recognise `git grep` as a file reader, so the `Read(.env)` deny does not bind
it. Nor can a prefix rule fix it — a flag put second escapes any pin, which is the same
reason `gh issue create` is not pinned to this repository two sections above. So `git grep`
sits on the allowlist as a *guardrail against a session doing what it was not sent to do*,
which is what the whole file is, and not as a sandbox. `git ls-files` carries no such flag
and covers the failure that was actually reported; **if that trade is not wanted, `git grep`
is the one line to delete.**

`git grep` does not reach the Archive, which is not in git — that is what `ls` and `Read`
are for, and it is why the prompt spells out the Archive's layout.

**And `WebFetch` is not a reader either.** It is a small model answering a prompt over
converted markdown, so the site is a *paraphrase* of the data and not a view of it: two
fetches of the same box score disagreed with each other about play numbering (#148 §5).
Nothing positional taken from it can be trusted, and anything load-bearing has to be asked
for by content and corroborated against the Archive.

**`gh issue create` is not pinned to this repository, and could not usefully be.** `gh`
infers the repo from the checkout it runs in, so the default is right; the rules that would
*enforce* it — a `--repo` prefix allow, or a `--repo` deny — are escaped by putting the flag
second, which is what makes them worse than nothing. The allowlist is a guardrail against a
session doing what it was not sent to do, and the switch below is what covers the rest.

Two consequences worth stating. The session **cannot write to the repository**, so the rule
in `CLAUDE.md` about recording a new feed quirk in `docs/api-recon.md` in the same pass
bends here: the session quotes the paragraph in the issue instead, and a human lands it.
And this is not a project `.claude/settings.json` — those rules would apply to every
interactive session anybody opens in this repo, granting them quietly and alerting
healthchecks.io every time one of them was asked a question. `--settings` is per-launch.

**A `Notification` hook as the safety net.** Whatever the allowlist turns out to be missing,
Claude Code fires its `Notification` hook when a session starts waiting on a human, and the
same settings file wires that to `scripts/quarantine-stall-alert.sh`: it creates (upsert, so
it converges on one) and raises the switch **wpbl quarantine session**, with the tmux session
name, what is being waited on, and the transcript path in the body. It re-arms — green, then
red — because healthchecks.io notifies on a change of status, so a second stall against a
check that is already down would mail nobody. The same script is what
`scripts/quarantine-watch.sh` pipes a notification of its own making into when it cannot
*start* a session at all, latched to one alert per spell rather than one every five minutes:
a quarantine nothing could be launched at is the same failure a step earlier.

It deliberately does **not** fire on `idle_prompt`. The session is told to investigate, write
it up and *wait*, so it idles at the end of every good run; alerting on that would page a
human every time the feature worked, and the push notification is what says the work is done.

**The one prompt this cannot catch is the workspace trust dialog.** Claude Code asks whether
you trust a folder before it loads anything from that folder, including the hook that would
report the stall — verified on 2026-08-15, when a session launched into an untrusted checkout
sat at the dialog for a minute and a half without sending anything anywhere, and moved only
when a human answered it. So it is a precondition rather than a safety
net: the poller reads Claude Code's own record of it, refuses to launch into a checkout it
can see is untrusted, and raises the same switch to say so. Unknown is not untrusted — a
missing or reshaped `~/.claude.json` lets the launch go ahead, because grounding the feature
over a renamed JSON key would be the worse failure.

### Standing it up

```sh
./scripts/quarantine-watch.sh install    # writes the user units, enables the timer
./scripts/quarantine-watch.sh status     # timer, trust, state file, open investigations
DRY_RUN=1 ./scripts/quarantine-watch.sh  # one poll that launches nothing
./scripts/quarantine-watch.sh remove
```

**Accept the trust dialog in this checkout once**, or nothing above matters:
`claude` in the repo, answer "Yes, I trust this folder", quit. `status` says which state it
is in. To exercise the stall alert by hand without waiting for one:

```sh
printf '%s' '{"notification_type":"permission_prompt","message":"a drill"}' \
  | ./scripts/quarantine-stall-alert.sh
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

### What has been proved on this, and what has not

Proved on 2026-08-15, on Homelab, against the real healthchecks.io account:

- **The allowlist decides what it says it decides.** A session started with this settings
  file ran `gh issue create --help` and `gh issue list`, read the Archive, and wrote a file
  under `/tmp` and read it back, with nothing to approve — and was refused `.env`, `curl`,
  `jq` and a write inside the checkout. The probe ran in print mode, where an unmatched rule
  denies rather than prompts, so what it proves is which rules match; and it ran under
  `--permission-mode acceptEdits`, which auto-approves edits in the working directory, so the
  refusal of a write into the checkout is the `Edit(./**)` deny rule and not the absence of a
  grant. The interactive half is the drill below.
- **A stalled session raises the alarm.** A session left sitting at a real permission prompt
  fired the `Notification` hook within ten seconds; *wpbl quarantine session* was
  created with the account's email integration attached, went red, and its body named the
  tmux session to attach to and the transcript to read.
- **The matcher is honoured, so a good run stays quiet.** The same session, launched with the
  matcher changed to a type that does not match, sat at the same prompt for fifty seconds and
  the hook never ran — which is what the exclusion of `idle_prompt` rests on.
- **The trust dialog is not covered by any of that**, which is why it is a precondition —
  see above. That finding came out of this drill rather than out of the design.
- **The push notification reaches the phone, and the session it opens can be steered
  (#134).** Proved not by the drill but by the real thing: the quarantine of 2026-08-15
  opened a session unattended — `scripts/quarantine-watch.sh`, Remote Control connecting on
  its own, nobody at the terminal — and its `PushNotification` arrived on the phone; tapping
  the notification opened the session and it took steering. This was the poller's own launch
  path end to end, not a synthetic prompt, so it retires the "watcher nobody has seen fire"
  standard the capture switch and the uptime monitor were held to. Transcript:
  `~/.local/state/wpbl-stats/quarantine-sessions/quarantine-20f8lv4g5kfttfg1.log`.
- **A whole investigation, start to finish (#133).** The same 2026-08-15 session, read end
  to end afterward, did the whole path with no prompt anywhere in it, reached a real
  finding, and filed it as #140 — the steal-of-home scoring bug that became spec #141 and
  the fix that followed. The one tool it lacked, `gh issue comment`, it handled the designed
  way: it wrote the addition into its verdict rather than stalling on a prompt for it.

  This bullet used to say the session "listed `archive/rest/boxscore` and read the game's
  snapshots with Read and Grep". Both halves were wrong, and finding out how wrong is what
  #148 is: there is no `Grep` tool in this build, and `20f8lv4g5kfttfg1` — the game it was
  investigating — has never been in the checkout's frozen `./archive` at all. Whatever that
  session read, it was not that game's snapshots from there. What is proved is the path and
  the finding, not the Archive half of the method; the Archive half is proved by the next
  investigation to run under the pull and the paths above.

Nothing on this watcher is believed-rather-than-seen any longer: both halves that once
were — a real quarantine investigated start to finish, and its notification reaching a
phone that could then steer the session — fired on the 2026-08-15 quarantine, whose
transcript is the one named above. What still wants a person is only the standing habit of
reading each real investigation's transcript, so anything it had to ask for lands in the
settings file rather than in an answer.

## The reconciliation sweep has two findings and two switches

`scripts/reconciliation-check.sh`, 05:00 UTC nightly from root's crontab on the droplet.
It is the second watcher with a finding to report, and since ADR-0011 it has **two**
findings that mean opposite things, on two checks: **wpbl reconciliation** and **wpbl
unattributed disagreement**.

A game that disagrees is not an emergency, and since ADR-0011 it is not a hole in the site
either — the lines it names publish the league's own figures. The provider revises
play-by-play for days after a game is final, so a game that fails to reconcile tonight often
reconciles by itself — the 2026-08-07 game healed its own missing-id defect within hours of
being caught by it. That is why the switch above reports the transition and clears itself
when the game reconciles, and why neither watcher pages anybody: a self-healing condition
that mails once and then says so when it heals is a notification, and one that mails until a
human intervenes is the mistake the access-log section below refuses to make. It is also
*reported* on the site itself — the footer of every page carries a count linking to
`/quarantine`.

### Finding one: past the window — switch *wpbl reconciliation*

The terminal case. Capture stops listening to a game `Capture__ReconciliationDays` after it
completes, and once it has, no correction the provider ever publishes will be captured. A
game still disagreeing at that moment is not waiting for anything, and the only remaining
repair is a parser change made against snapshots already in the Archive. Nothing errors when
that happens and nothing stops running, and since ADR-0011 nothing is missing from the site
either — what is settled is that this game's figures are the league's for good unless
somebody changes the parser. Silence is not a sufficient alarm for that, so the sweep pings
`/fail` on a finding as well as on a failure. The ping body names the games, and
healthchecks.io quotes it in the notification. Every body from this switch opens
`PAST WINDOW —`.

This finding is deliberately wider than the switch above it: it names a game whatever its
attribution, including the league's own defects, because what it reports is that a game has
stopped being able to change rather than that somebody has to act tonight. So
`dtksss0az7dpa97f` and `mksw641s8uwrx6vp` hold it red indefinitely, and that is the standing
condition #169 built the second switch to stop from masking anything — it is the quiet
finding, and the loud one is underneath.

### Finding two: an unattributed disagreement — switch *wpbl unattributed disagreement*

New with ADR-0011 and issue #169. A disagreement whose cause `QuarantineCauses` cannot
attribute — a bare `derived 9, boxscore 6`, or team totals that disagree without naming a
player — used to be caught by the archive gate, which refused to ship until somebody worked
it out. ADR-0011 narrows that gate to the shapes attributable to *this site's own reading*
(`matches no rostered player`, `is on neither roster`, `no boxscore entry`), so the
ambiguous ones pass the gate, and the affected lines publish the league's official figures
while nobody has established whose reading is wrong.

That is the intended trade and it is what makes this switch load-bearing: **it becomes the
only thing in the system that says a parser bug shipped**, for the roughly half of
disagreement shapes that carry no cause (ADR-0005). It reports on any game, window or no
window — waiting cannot fix a parser. Every body from this switch opens `UNATTRIBUTED —`
and ends with what to do about it.

The gate narrowing itself is issue #168 and lands separately. Until it does, an
unattributed disagreement is both reported here and still blocking the deploy — noisier
than the end state, never quieter, so the order the two land in does not matter.

`team totals` is treated as *unattributed* on purpose. It classifies to prose, but the
prose says a play "was read wrong without it being clear which": it names no party, and
ADR-0011 deliberately leaves it out of the narrowed gate, so nothing else would ever
mention it.

### Why two switches and not one

This was the open question in #169. `heartbeat /fail` holds a switch down until a later run
finds nothing, which is right for both findings taken alone — neither condition clears by
itself. The problem is that **healthchecks.io notifies on a change of *status*, not on a
ping**: a `/fail` against a check that is already down mails nobody. This project has been
bitten by that twice, once on the quarantine switch and once badly enough that
`scripts/quarantine-stall-alert.sh` re-arms green-then-red on every alert to work around
it.

Share one switch and the arithmetic is: a past-window game is a standing condition that can
sit there for weeks — `dtksss0az7dpa97f` and `mksw641s8uwrx6vp` sat there for most of
August — it holds the switch down, and every unattributed finding arriving underneath it is
silent. That inverts the two in exactly the wrong direction. Past the window is the quiet
one: the provider has stopped correcting a game, which is a curation decision nobody has to
make tonight. Unattributed is the loud one, and after ADR-0011 nothing else says it.

Re-arming a single switch (green, then red, on every finding, the way
`quarantine-stall-alert.sh` does) was the alternative that keeps one switch and dodges the
masking. It was rejected: this sweep's findings are standing conditions rather than events,
so re-arming would mail every night about the same unfixable game — and a switch that mails
nightly about something nobody can act on today is how people learn to ignore the ones that
matter, which is the same argument the access-log section below makes for having no switch
at all.

What two costs: one more check to create by hand, one more line in `reconciliation.env`,
and two alerts instead of one on a night the whole run fails. That last is accepted
deliberately — a run that died looked for neither finding, and a switch left green after a
crash means "nothing was looked at" while showing "all clear".

Both switches are pinged on every run, `/start` then green or `/fail`, so both remain
dead-man's switches for a sweep that stops sweeping.

ADR-0011's consequence paragraph on this ("`scripts/reconciliation-check.sh` sends one
summary to one switch, so either the wording separates them or…") was written before the
question was settled and assumes one switch. #169 settled it as two, and did the wording as
well. The ADR is not wrong about what it asked for, but a reader arriving from it should
know the premise moved.

### What two switches does *not* fix

Splitting the switches stops the past-window finding masking the unattributed one. It does
**not** stop an unattributed finding masking *another* unattributed finding: game A goes red
on Monday, game B joins it on Tuesday, and Tuesday's `/fail` lands on a check that is
already down, so it mails nobody. That is the same trap the quarantine switch section calls
"the second game is the trap, and the re-arm is the answer" — and re-arming is rejected here
for the reason given above, that these are standing conditions and a nightly re-arm would
mail every night about a game nobody can fix today.

The mitigation is that every body lists the **whole** current set, not the delta, so a human
opening the standing alert sees game B. The gap is that nothing new arrives to make them
open it. Stated rather than solved: a delta-aware re-arm needs the sweep to remember what it
reported last night, which is state this script does not have and which is not worth
inventing before a second unattributed game has ever coexisted with a first.

### One more latent gap

The predicate reproduces `QuarantineCauses.Classify`, not `.Explain`. `Explain` overlays a
curated note keyed on game id, so a game whose cause a person has already worked out by hand
would still be reported here as unattributed. The notes map is empty today and has held
exactly one entry ever (ADR-0005, self-expiring), so this is latent — but it is the first
thing to fix if curated notes come back.

### The one duplication to watch

The sweep is SQL and cannot call `QuarantineCauses`, so the six reason-string fragments it
attributes on are written out a second time, in `ATTRIBUTED_FRAGMENTS` at the top of the
script. A renamed fragment would not error — it would silently reclassify an attributed
game as unattributed, or the reverse — so
`ReconciliationSweepTests.TheFragmentsItAttributesOn_AreTheOnesQuarantineCausesActuallyUses`
asserts every fragment still appears in `src/WpblStats.Core/Curation/QuarantineCauses.cs`.
Change one there and that test is what tells you to change it here.

**`RECONCILIATION_DAYS` in `/etc/wpbl/reconciliation.env` must match the *running*
capture's `Capture__ReconciliationDays`** — the sweep is asserting a fact about when
capture stopped, and if the two disagree it alerts about games still being watched, or
alerts late about games already past saving. Two settings rather than one because the sweep
must not need capture's credentials to read a number out of `capture.env`.

Both are **12** as of 2026-08-09, set in one pass: capture deployed onto `sha-5b60661`,
whose image default is 12, and this file moved 5 → 12 immediately after (#77).

**The trap is that capture ships only when someone runs `scripts/ship.sh --capture`**,
never with web, so the source default and the running one
drift apart silently — for a day they were 12 and 5. Do not read the window off
`CaptureOptions.ReconciliationDays` in the working tree. Read the running image from
`docker ps` on the droplet, then read the default at *that* commit. Any future hand-deploy
of capture must re-check this file in the same pass.

Verify it behaviourally rather than by tag: after a deploy, `docker compose -p wpbl-capture
logs` lists every game capture holds a socket on, with its intent. Games past the old bound
appearing as `capturing (Reconciliation)` is the window actually being longer — that is how
the 12 was confirmed, with three games six-plus days final back under watch.

## The Vault push pings on a verified copy, not a finished one

`scripts/vault-push.sh`, 06:30 nightly from Homelab's crontab — switch *wpbl vault-push*.
It copies everything under `$WPBL_DATA_ROOT/wpbl-only/` to a Backblaze B2 bucket through an
`rclone crypt` remote ([ADR-0009](../docs/adr/0009-homelab-only-data-leaves-homelab-encrypted.md),
#114), which is the only off-site copy the site's traffic history, the frozen capture tree
and the edge analytics store have.

**06:30 is last on purpose, and that is the rule rather than the slot.** This job reads
what the other nightly jobs write, so every one of them has to have finished: archive-pull
at 04:30, access-log-pull at 05:30, edge-analytics-pull at 06:00. It was documented at
06:00 until #115 enrolled the edge store and collided with that pull. Anything enrolled in
`wpbl-only` later goes *before* this, and this one moves later — never the reverse.

**It is running.** `scripts/wizard-vault.sh` ran on 2026-09-05 and the first push carried
all 23,920 objects (2.3 GiB) up clean.

The ping fires **after a verification passes**, never after the copy alone. A green
`rclone copy` only means bytes of the right length reached a bucket, and a copy nobody has
read back is believed in and does not exist. What that verification can be, though, is
capped by B2's free tier, and the cap is a decision rather than an accident — read the next
section before assuming green means more than it does.

It is also the mechanism that notices the failure the 90-day lifecycle window exists to
survive. A compromised Homelab uploading junk on schedule would ping green every night if
the ping followed the copy — and 90 days later B2 would expire the last good version. With
the check in front of the ping, the junk shows up as a difference. The proof of that is not
theoretical: overwriting a Vault object with same-size, same-mtime random bytes is skipped
silently by `rclone copy` and caught by `cryptcheck`, which is the case the tests pin.

## What a green Vault push proves, and how long the full proof takes

Not "the Vault provably matches Homelab" — that sentence was here until 2026-09-05 and it
was writing a cheque the free tier will not cash. `rclone cryptcheck` fetches each object's
nonce before it can hash it: **one Class B transaction per object**, against a free-tier
allowance of **2,500 a day**, for a store of ~24,000 objects. The first real verification
died on `403 download_cap_exceeded` partway through, and no amount of retrying fixes it — a
whole-store cryptcheck cannot complete inside a day and gets further from it as the store
grows.

**The caps stay at the free tier** (decided 2026-09-05, recorded in ADR-0009). Raising them
is a few dollars a month for a keep-forever store whose appeal is that keeping costs
nothing. "Just raise the cap" is reopening that decision, not fixing a bug.

So the ping now sits behind three checks, and green means all three passed *tonight*:

| Check | Scope | Cost |
| --- | --- | --- |
| `rclone check --size-only` | **every** object, every night | listings only — Class C, ~two dozen calls |
| cryptcheck of the delta | everything new or changed since the last green run | one Class B per file; a handful on a normal night |
| cryptcheck of a backlog slice | up to `VERIFY_BUDGET` (default 2,000) not-yet-proven objects, oldest first | one Class B per file |

What that buys, stated plainly so nobody has to infer it from an exit code:

- **A missing or truncated object is an alert the next morning.** The size check runs over
  the whole store every night, and crypt reports decrypted sizes, so the comparison is
  exact rather than a heuristic.
- **Whatever the night actually pushed is proven in full**, always. The weakest claim in
  the Vault is never about bytes that just arrived.
- **Length-preserving corruption is caught within one cycle** — every object gets read back
  and hash-compared once per cycle, and at 2,000 a night a cycle over 24,000 objects is
  about **twelve nights**. Then it starts again, so no object is ever more than a cycle away
  from having been proven. The first cycle opened 2026-09-05 and its first *productive*
  slice is the run of **2026-09-07**, because the day the caps were discovered had already
  spent its allowance on the failed whole-store check — so the initial 23,920 are all proven
  once by around **2026-09-18**.

**The load-bearing number is the cycle length against the 90-day window**, not the cap. The
90 days is the time allowed to notice a garbage overwrite before the last good version
expires; a twelve-night cycle sits comfortably inside it. A much larger Vault, or a much
smaller `VERIFY_BUDGET`, is what would erode that margin — and that is the arithmetic to
redo before changing either.

A night where B2's cap is hit anyway (something else spent the day's allowance) is **not**
reported as a Vault fault: the run logs a `WARNING`, leaves the unproven slice at the head
of tomorrow's queue, and stays green on the size check and the delta. A 403 is evidence
about the bill, not about the bytes. The cycle bookkeeping — watermark, proven list, cycle
start — lives in `$WPBL_DATA_ROOT/backups/vault-verify/` (`VAULT_PUSH_STATE_DIR`); deleting it
costs a fresh cycle and nothing else.

**Grace is 3 hours, not the usual 2.** The frozen capture tree is 2.9 GB and the first push
carries all of it; steady-state nights carry the day's access-log lines and take seconds.
**Timezone is `America/Los_Angeles`** — Homelab's, like the Archive pull's and unlike the
droplet's four.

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

The tripwire has since been hit from the other direction, by a different job. See the next
section — the two look like siblings that should agree and they are not, and the difference
is entirely in how long the source holds the data.

## The edge-analytics switch waits for three misses

`scripts/edge-analytics-pull.sh` (#116) is the sibling of the job above and it reaches the
opposite conclusion, because Cloudflare keeps **8 days** where the droplet keeps 30. That
is short enough that "tomorrow's run collects it" stops being an argument and starts being
a countdown, so this job is watched. It is the case the section above named in advance.

It is also the only switch here that alerts on more than one missed slot, and that needs
saying out loud because it looks like a typo:

- cron `0 6 * * *`, timezone `America/Los_Angeles` (Homelab's zone, not the droplet's)
- grace **180000 seconds — 50 hours**, not the 7200 every other nightly check uses

Fifty is 48 plus 2: two whole slots allowed to pass unremarked, plus the same two hours the
other nightly checks allow a run to finish in. So the alert lands shortly after the *third*
consecutive 06:00 goes by without a ping.

The reason is that this job is partly self-healing and the switch should only fire once it
has stopped being so. Every run walks the last seven complete UTC days and fetches the ones
the store is missing, so a single missed night is repaired by the next run with nothing
lost. What a run cannot repair is a day that has fallen out of Cloudflare's window
entirely, and at seven days of lookback against an eight-day window there is one day of
slack. Three misses is where that slack starts being spent rather than merely dipped into;
one miss is a night the system already handles, and a switch that fires for something the
next run fixes is a switch people learn to acknowledge without reading.

**Do not "correct" the grace down to 7200 to match its neighbours.** That would turn a
self-repairing night into a page, which is the failure the access-log section above spends
a paragraph arguing against.

**Since #119 the grace has a cost, and it is not zero.** The same job now takes a nightly
`path -> tier` snapshot off the origin's admin listener, and that series does **not**
gap-fill: `game.Settled` is computed from the row as it stands with no transition history,
so a night without a snapshot is a permanent hole rather than something the next run
collects. Three missed nights therefore costs up to two lost snapshots while costing the two
Cloudflare series nothing.

It gets **no switch of its own**, deliberately. A second dead-man's switch on the same
nightly job fires for exactly the same silence, so the only thing a second alert adds is a
second thing to acknowledge — and the first one people learn to ignore is the one that
mattered. One switch, tuned for the likely failure (the job stops), with a known cost for
the rare one. If snapshots ever become the point of this job rather than a passenger on it,
split the job before splitting the switch.

What the switch cannot see is the snapshot fetch being refused while the rest of the run
succeeds, which is the state until #119 reaches production — the site deploys from `main`,
and until it does the droplet binds no admin listener to connect to. The job logs the skip
and keeps going, and that tolerance expires on its own:
`EDGE_ANALYTICS_FRESHNESS_DEPLOYED_BY` (2026-09-19), after which a 404 fails the run and
trips the switch like anything else. Moving that date forward needs a reason; deleting it
leaves a job that reports success while collecting nothing.

`EDGE_ANALYTICS_HEALTHCHECK_URL` in Homelab's `.env`, above the tf-sync managed block so a
`tf-sync.sh` run does not clobber it — the same placement, for the same reason, as
`ARCHIVE_PULL_HEALTHCHECK_URL`.

The job also fails **loudly and writes nothing** for a day whose crawler query comes back
at ≥90% of the API's 10,000-row cap. That is a different kind of protection from the switch
and worth not confusing with it: the switch notices a job that stopped, and the guard
notices a job that ran and got half an answer. A silently partial day would never trip the
switch at all, because the job would have succeeded. See the script's header and
[`ANALYTICS.md`](ANALYTICS.md).

### The failure that actually happened: cron points at a working tree

Worth reading before designing the next unattended job, because the switch performed
exactly as specified and the outage still lasted six nights.

Every nightly job here is invoked by absolute path into `~/wpbl-stats`,
which is a **working tree** — a mutable thing with a branch. `edge-analytics-pull.sh`
existed only on `epic-115`; the checkout moved to another branch, and the file cron was
pointed at stopped existing. Six runs went into `No such file or directory` in a log nobody
reads. The switch could not rescue it, because this switch alerts on the *third* missed
night by design (above), and by then a red check on a job known to be mid-development read
as weather rather than as a fault.

The crontab line now guards the case it can (`scripts/edge-analytics-pull.sh`'s header
carries it verbatim): if the script is not there, it pings the switch's `/fail` directly
using the URL read out of `.env`. That is deliberate in its one detail — `.env` is
untracked, so it is the one file in that directory that *cannot* be taken away by a branch
change — and `/fail` marks the check down immediately rather than after the 50-hour grace.

**That is a smoke alarm, not a fix, and the difference is the point.** The real defect is
that unattended jobs run out of a tree a human edits, and this repo has no answer for it:
`archive-pull.sh`, `access-log-pull.sh` and (once the wizard runs) `vault-push.sh` have the
same shape. They are safer only because they are on `main` and every branch that gets
checked out has them — which is a property of recent history, not a guarantee. A checkout
on an old tag or a detached ref breaks all four. Anyone building a fifth job should either
add the same guard or, better, give the cron jobs a checkout of their own that nobody
develops in.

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
  run now counts what the check actually covered and fails unless that is a whole-Archive
  number — `matched >= expected`, not `==`, for the reason in the next paragraph.
- **Absolute times need the trailing `Z`.** Without it rclone reads them in the box's local
  zone, and on Homelab that is seven hours of silently wrong scope — which would land in
  the vacuous-pass trap above rather than erroring.

The scoped check is sound because rclone stamps a downloaded file with the source object's
own modtime, so the cutoff partitions both sides identically; verified against the live
bucket rather than assumed.

**An object leaving the cutoff is not a hole in the coverage (#158).** Five nights between
2026-08-18 and 2026-09-01 pinged `/fail` with *more* coverage than the bucket admitted to
holding — `the check covered 5450 objects but the bucket held 5447`. The Archive is
append-only as a record, but not as a set of objects: a game's frame log is one object,
`ws/<game>/<date>.jsonl`, and capture re-uploads it whole on every append — a couple a
minute, all day, game or no game. Each re-upload carries that object past the cutoff, so
"everything older than `RUN_START`" is a set that *shrinks* while the run works. The check
takes ~12 minutes and the count that follows it takes seconds, so a frame log rewritten in
between is in the first and not the second, and `matched` lands a little above `expected` —
by 1 on a quiet night, by 18 on a busy one. (Not rclone re-reading the cutoff against a
moving clock, which was the first guess: it resolves an absolute `--min-age` once, when it
builds the filter, and a single invocation's scope holds still.) The guard is `-ge`, the
count is deliberately taken *after* the check so the drift can only run that way, and the
gap is logged rather than tolerated in silence. A cutoff that excluded the Archive still
leaves `matched` at ~0, which is not `>=` a bucket-sized count.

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

Expect a different *string* if this drill is re-run: since #139, Caddy holds a request
whose upstream refuses the dial for up to 60s before giving up (deploy/Caddyfile, the
apex `reverse_proxy`), which is longer than UptimeRobot's own request timeout. A stopped
web container should therefore log down as a timeout rather than `502 Bad Gateway`. The
detection is unchanged and so is the latency above; only the recorded reason moves.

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

Nine of the eleven watchers needed an account before they were anything but code — seven
dead-man's switches and the quarantine switch on healthchecks.io, and the uptime monitor
on UptimeRobot — and neither
service can be signed up for unattended. Both accounts now exist; what follows is what each
one holds, and how to check it is still what it should be.

### The seven dead-man's switches and the quarantine switch (#44)

Nothing here waits on the site being public. A dead-man's switch is an **outbound** ping
from the machine doing the work, so it needs no public DNS, no open port and no reachable
origin — which is why Homelab, behind a home router with no public address, can be watched
at all. The uptime monitor below is the opposite direction, which is why it could not be
created until the site was public.

1. **healthchecks.io** — the account exists, and so do nine checks. Eight are wired and
   reporting. *wpbl quarantine session* is not wired to anything and is not meant to be:
   `scripts/quarantine-stall-alert.sh` creates it through the API the first time an
   investigation needs a human, so on a season where none does it sits in `new`, which is
   correct. *wpbl unattributed disagreement* was created and wired on 2026-08-31 —
   see its entry below.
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
   - *wpbl vault-push* — ✅ wired by `scripts/wizard-vault.sh` on 2026-09-05, cron
     `30 6 * * *` **America/Los_Angeles**, grace 3 hours (the first push carried 2.3 GiB;
     later ones are seconds plus the night's verification slice).
     `VAULT_PUSH_HEALTHCHECK_URL` in Homelab's `.env`, outside the tf-sync
     managed block so a `tf-sync.sh` run does not clobber it. Like *wpbl reconciliation* it
     is **created paused** and un-paused by its first real ping. It reports only on
     silence, and the thing that makes silence meaningful is what stands in front of the
     ping — which is three checks and not one, for reasons of cost: see [what a green push
     proves](#what-a-green-vault-push-proves-and-how-long-the-full-proof-takes).
   - *wpbl edge analytics* — ✅ wired, cron `0 6 * * *` **America/Los_Angeles**, grace
     **180000 seconds (50 hours)**, which is the odd number on this list and is deliberate:
     it alerts on three consecutive misses rather than one, because the job repairs a
     single missed night by itself — for two of its three series. The third, #119's nightly
     freshness snapshot, repairs nothing and is a permanent hole per missed night; it shares
     this switch anyway. [Its section](#the-edge-analytics-switch-waits-for-three-misses)
     is the one to read before touching that number.
     `EDGE_ANALYTICS_HEALTHCHECK_URL` in Homelab's `.env`, in the same place and for the
     same reason as the line above. Created and pinged by a real run in the same session
     (2026-08-19), so it never sat in `new` — see the trap about that further down.
   - *wpbl reconciliation* — ✅ wired, cron `0 5 * * *` **UTC**, grace 2 hours.
     `RECONCILIATION_HEALTHCHECK_URL` in `/etc/wpbl/reconciliation.env` on the droplet.
     Unlike the three above it also pings `/fail` on a *finding* — the "past the window"
     one, and since #169 only that one; see
     [its section](#the-reconciliation-sweep-has-two-findings-and-two-switches).
     It was created paused, because a check with no cron behind it goes down two hours
     after its first missed slot and alerts about nothing; the first real ping un-paused
     it, which is the pattern to repeat for any switch created before its job exists.
   - *wpbl unattributed disagreement* — ✅ wired, cron `0 5 * * *` **UTC**, grace 2 hours,
     through `UNATTRIBUTED_HEALTHCHECK_URL` in `/etc/wpbl/reconciliation.env`. Same script
     and same schedule as *wpbl reconciliation*, and like it, **created paused** on
     2026-08-31 — a check with no cron behind it goes down two hours after its first missed
     slot and alerts about nothing, so the first real ping is what un-pauses it. It has its
     own check rather than sharing the one above because a `/fail` against a check that is
     already down mails nobody — [the reasoning in
     full](#why-two-switches-and-not-one). If the URL is ever unset the sweep logs
     `no dead-man's switch configured (UNATTRIBUTED_HEALTHCHECK_URL is unset) — nothing is
     watching this job` on every run, the past-window switch goes on working, and the
     unattributed finding is in the cron log and nowhere else.
   - *wpbl quarantine* — ✅ wired (`Monitoring__QuarantineSwitchUrl` in `/etc/wpbl/wpbl.env`
     on the droplet, which is root-owned, so wiring it is a root step and not a `deploy`
     one), and the odd one out in every respect. **Silence from it must never alert**: it is pinged only when a game enters
     or leaves quarantine, plus once when the web process finishes its startup drain, so
     weeks of nothing is the normal state of a site where everything reconciles.
     healthchecks.io always carries a schedule, so its period *and* grace are both set to
     the maximum the API accepts — 31536000 seconds, a year — rather than trying to switch
     the schedule off. The alert has to come from the ping and never from the gap between
     pings, which is the inverse of every other check on this page; do not "tidy" that
     period down. **Wire a switch like this only once the code that pings it is deployed**
     — before that there is nothing to ping it, and the check sits harmlessly in `new`. The
     first ping was the startup sync, seconds after the restart that wired it. The whole
     path was proved end to end before that: a web container
     run against the dev database with the real ping URL sent the startup sync, and
     healthchecks.io recorded its body intact (`No quarantined games.` at the time; the
     all-clear now reads `No game disagrees for a reason that may be this site's.`, #171),
     so a `/fail` body naming games will be quoted in the notification. See [its
     section](#the-quarantine-switch-is-inside-the-thing-it-watches-on-purpose).
   - *wpbl quarantine session* — ✅ created by `scripts/quarantine-stall-alert.sh` on first
     use, period and grace at the maximum for the same reason as the check above: it only
     ever has something to *say*, and silence from it is a season in which every
     investigation ran unattended to the end. It is the only check here nobody has to wire,
     because the thing that raises it also creates it — a switch that needed a dashboard
     step before an unattended feature worked is a switch that would be missing on the night
     it was needed. See [the section on the investigation
     itself](#a-quarantine-also-opens-an-investigation-on-homelab).

   **Each check's timezone must match the box its cron runs on**, which is not the same
   box twice: the droplet is UTC, Homelab is `America/Los_Angeles`. A nightly check set to
   the wrong zone is off by the offset every single night — comfortably outside a 2-hour
   grace, so it does not degrade, it just alerts daily about a job that ran fine.

   Prefer a cron expression to a plain period for the two nightly jobs. A period slides to
   wherever the last ping landed, so re-running a job by hand at noon quietly moves the
   alarm to noon; a cron expression knows when the job is actually due.

   All four scripts ping `/start` first and `/fail` on failure, so a check shows duration
   and distinguishes "failed" from "never ran". An unwired one logs `no dead-man's switch
   configured — nothing is watching this job` on every run, which is the honest thing for
   it to say.

   Ping URLs are capability URLs — anyone holding one can ping or fail the check. They
   live in the 0600 env files with the other secrets, never in the repository.

   **A check that has never been pinged never alerts.** It sits in `new` indefinitely and
   looks untroubled, because healthchecks.io has no idea yet what its normal looks like.
   So "the check isn't red" is not evidence a newly wired job is watched — only the first
   successful ping moves a check into a state where silence means something. That trap was
   #45's to clear, and it is cleared: all three checks have pinged at least once. *wpbl
   edge analytics* was created the same way on purpose — a real run of the job put the
   first ping through it minutes after the check existed, rather than leaving a green-
   looking check to be trusted before anything had ever pinged it.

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
