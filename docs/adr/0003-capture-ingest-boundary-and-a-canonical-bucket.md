# The capture/ingest boundary, and a canonical bucket

## Status

Accepted — 2026-08-03. (The web host is no longer "deployed continuously by CI", as the
Context says: since 2026-11-15 it ships by hand from Homelab, [ADR-0013](0013-ci-is-local-and-github-only-records-the-verdict.md).
Nothing here depended on that.)

## Context

The pipeline has two jobs that a .NET reader would expect to find together, and this
decision pulls them apart. Both read from the provider, both write, and both run forever —
so "one worker service" is the obvious shape, and it was the shape the plan assumed.

It is the wrong shape, because the two jobs differ on the only axis that matters here:
**Capture is irreplaceable and Ingest is replayable.**

TrackMan events and `boxscore_updated` deltas exist only on the websocket, only while it is
connected. A capture process restarted in the third inning loses those frames permanently —
no backfill, no retry, and the inaugural season happens once. Ingest, by contrast, reads
the Archive and writes Postgres; every row it produces can be reproduced by running it
again over the same bytes. Losing an ingest run costs minutes.

Two more facts shaped this. Ingest lived in a standalone `WpblStats.Ingest` Worker
deployable, which — now that the web host is being deployed continuously by CI — is a second
deployable carrying a job whose output the web host is the only consumer of. And the
Archive lived on the home machine (Homelab) and was synced *up* to a bucket as backup,
which made a desktop the serving path's single point of failure for irreplaceable data.

## Decision

**The process boundary sits exactly on the irreplaceable/replayable line.**

**Capture runs alone, in its own container**, ported from `tools/capture.py` to .NET so the
pipeline is one language and one runtime. It is excluded from automatic deploys: pushing to
main never restarts it. Capture restarts are a deliberate, manually timed action taken
outside game hours.

> Amended by #33: **one loop inside capture contains its failures rather than dying
> loudly.** The league's WordPress player directory — portraits, bios, hometowns — is
> captured daily by `LeagueSiteCapture` alongside the game loops, and it logs and
> retries instead of taking the host down. The rule above is not weakened, because it was
> never about capture as a process: it is about the irreplaceable/replayable line. A missed
> frame is gone forever; a missed player directory is refetchable tomorrow. Applying the
> louder policy here would trade live game sockets — the irreplaceable side — for the news
> that a marketing site was down, which inverts the very ordering this ADR exists to
> enforce. The archive key shape gains a prefix for the second provider,
> `wp/players/<stamp>-p<NN>.json`, and it is an interface like the others.
>
> Extended by #76: that loop now captures **four** collections from the same host —
> `wp/players/`, `wp/venues/`, `wp/teams/`, `wp/games/` — under one daily cadence and one
> capture stamp, in that order, because a game record names a venue and two teams by
> WordPress post id. Containment runs per collection as well as per cycle: one post type
> 404ing or changing shape must not cost the other three their day's capture, since they
> are independent collections that happen to share a host. Nothing else about the
> amendment changes — all four are refetchable tomorrow, and none of them may block
> stats ingestion.

**Ingest moves into the web host** as a hosted `BackgroundService`. The `WpblStats.Ingest`
Worker deployable retires. Exceptions are contained at the job-loop boundary — .NET's
default of tearing down the host when a background service throws is explicitly overridden,
because a bad snapshot must not take the site down. It logs and retries.

**The Archive's canonical home inverts.** The Spaces bucket is canonical; droplet disk is a
working copy. Capture writes to disk and syncs continuously up to the bucket; ingest reads
snapshots from the bucket, so the web host needs no archive volume and any topology can
replay history. Homelab stops being on the serving path and becomes an independent nightly
backup consumer, **pulling** from the bucket with credentials that exist only on Homelab.

**Reading and writing the Archive goes through one seam** — `IArchiveStore`, an abstraction
over listing and reading raw objects by key, with filesystem and S3 implementations. This
replaces ingest's local-directory assumption; tests keep using the filesystem
implementation, and a contract test runs against both.

**A scoped bucket key per consumer, not one for the box.** Capture and the backup crons
get read-write on this bucket only; the web host's ingest job gets read-only. None can see
any other bucket.

Homelab's nightly pull got a third key, read-only like ingest's, when #43 built it. The
promise above is that the second copy is fetched with *credentials that exist only on
Homelab*, and a key the droplet also holds is not that: it would mean the machine most
likely to be compromised knows how to read the backup, and that rotating it after such a
compromise silently breaks the backup at the same time.

> Amended by #115 — 2026-09-05: **Homelab still holds no key that can write to Spaces, and
> that is now a rule with a named alternative rather than a happy accident.** #118 proposed
> giving the edge analytics store a second copy in a Spaces bucket of its own, which would
> have put the first write-capable Spaces credential on Homelab since this ADR removed the
> last one — and the narrowest such key the provider can issue is still `readwrite` on a
> whole bucket, so the direction of the promise above would have been reversed to buy one
> store an off-site copy. That copy is real and wanted; it is
> [ADR-0009](0009-homelab-only-data-leaves-homelab-encrypted.md)'s Vault that provides it,
> to a different provider, with a key that cannot delete. So the answer to "this
> Homelab-only thing needs to survive Homelab" is the Vault, and never a Spaces key. The
> pull stays a pull.

## Considered options

**One combined worker** — capture and ingest in the same process, as the plan originally
had it. Rejected. It couples the deploy cadence of the most-frequently-restarted code to
the one process that must not restart, and it would put the read-only credential and the
read-write credential in the same address space.

**Ingest stays a separate deployable.** Rejected. Its output has exactly one consumer, the
single-instance web host, so separating them buys isolation nobody needs while costing a
second image, a second deploy step, and a second thing to notice has died. The isolation
argument that justifies capture's own container does not transfer: an ingest crash is
recoverable by rerunning it.

**Homelab keeps pushing to the bucket** (the original backup direction). Rejected on the
credential geometry. A push means the machine holding the second copy has write credentials
somewhere the first copy's host can reach; worse, in the old arrangement the droplet would
have needed credentials for Homelab. Pull-based means **no Homelab credentials exist on the
droplet at all**, so a droplet compromise cannot touch the second copy. It also means the
second copy is a strict consumer: nothing on the box can order it to delete.

**Droplet disk as canonical, bucket as backup** — the conventional arrangement, and the one
we came from. Rejected because it makes the most disposable component (a droplet that
Terraform can replace) the home of the least replaceable data, and because it forces ingest
to run wherever the disk is. With the bucket canonical, the droplet is genuinely cattle.

**Enabling bucket versioning later, when it's needed.** Rejected as a trap specific to this
data. An append-only archive never rewrites what it has already written, so turning
versioning on later leaves every object written before that moment unversioned *forever*.
Versioning is enabled at bucket creation, with `prevent_destroy`.

**A single bucket key for the whole box.** Rejected: the read-only ingest credential is the
cheapest possible mitigation for the most likely compromise. The web host is the
internet-facing process; it should not be able to corrupt the Archive.

**Cutting over to .NET capture on a chosen date.** Rejected in favour of running both
side-by-side across real game days and diffing the archives, because "the port lost nothing"
is a claim about bytes that only real games can settle. `capture.py` retires after the diff,
not before. The apparatus that diff needs — a replay server, a digest that normalises what
differs by construction, and a command that runs both recorders — is
`docs/capture-side-by-side.md` (#45); the real game days are #52.

**A single-runner guard for the in-process ingest job** (advisory lock or similar).
Rejected as premature: single-instance topology (ADR-0002) guarantees one runner today. It
becomes required work on the day a second web instance appears, alongside sticky sessions.

## Consequences

**Capture drifts from the deploy pipeline, deliberately.** Its image can lag main by days,
and updating it is a human action at a human-chosen hour. That is the point, but it means
capture is the one component where "deployed" and "on main" are not the same claim, and the
gap has to be watched rather than assumed away.

**"Excluded from deploys" is enforced by a compose profile.** Capture does not start with
`docker compose up`, which means a deploy cannot restart it — and equally that bringing
capture back after a box reboot is a human step that can be forgotten. The dead-man's switch
is what makes that forgetting survivable.

> Amended by #41: on the droplet the mechanism is stronger than a profile — capture is not
> in `deploy/docker-compose.prod.yml` at all, so the stack file a deploy runs has no way to
> name it. The profile in the local `docker-compose.yml` still holds for development. The
> consequence above is unchanged and, if anything, sharper: nothing on the box brings
> capture back on its own.
>
> Amended by #45, which deployed it: capture's own stack file also declares a compose
> **project** of its own, `wpbl-capture`. A separate file keeps a deploy from naming the
> service; a separate project keeps `down` and `--remove-orphans` — which act on a project,
> not a file — from reaching it either. `deploy/capture.sh` is the deliberate act, run as
> root because capture's env file holds the read-write key the deploy user must not read,
> and it refuses while the schedule says a game is in progress.

**Continuous sync is continuous only up to a point.** A live game's frame log is one growing
object and every sync rewrites it whole, so re-uploading it every cycle would cost gigabytes
of bucket writes (and versions) per game. Files that have stopped changing sync on the next
cycle; one still being appended to syncs on a slower cadence, which is a deliberate window —
losing the droplet mid-game costs the frames since that file's last upload. Local disk is
never the thing at risk: nothing is deleted, moved, or withheld to make a sync possible.

**A silent capture death is now the worst failure mode in the system**, because nothing
restarts it on a deploy and nothing downstream notices — ingest keeps happily processing the
frames that did arrive. Hence the dead-man's-switch on capture's write/sync cycle, which is
the single most important alert here: one signal covers process death, a wedged websocket, a
failed sync, and a full disk.

> Amended by #44: **a wedged websocket is the one item on that list the switch cannot
> see.** A socket that is open but silent leaves every cycle completing, every sync
> succeeding and the switch pinging while nothing is recorded — the failure shaped most
> like health. It is handled inside capture instead of by an alert: silence for
> `Capture:SilenceSeconds` on a game capture believes is live is treated as a dead socket
> and reconnected, bounded by `Capture:MaxSilentReconnects` because the belief that a game
> is live can itself be wrong (api-recon quirk 16). Self-healing beats paging: a reconnect
> costs an `error` line in the frame log, and the alternative alert fires during rain
> delays and fixes nothing. See `deploy/MONITORING.md`.

> Amended by #68: **capture now holds sockets that are expected to be silent for days.**
> TrackMan reconciles days after a game is final, and the burst it emits is the only
> uncapped copy of that data, so a game is watched for `Capture:ReconciliationDays` past
> the point it stopped being live — a socket that will say nothing at all, most nights,
> for most of a working week. That is the shape `Capture__CaptureAll` is kept out of
> production for, and what makes it acceptable here is that the window closes: the watch
> is bounded per game and the same `Capture:MaxSilentReconnects` bound applies, so a quiet
> socket is settled into rather than reconnected forever. It costs the ghost entries a
> socket each, because nothing in the payload distinguishes a game the provider forgot to
> close out from one that never started. Capture is unrepeatable — the burst fires once —
> so the cheap standing cost buys the only chance at it.

> Amended by #86: **a failed write now silences the switch until capture is restarted.**
> `WorkingCopy.Healthy` used to mean "the most recent write worked", which was the same
> sentence while there was one writer per cycle; with two snapshot writers per game and a
> frame log per live socket it is not, and one writer succeeding masked another failing —
> the switch reporting a healthy capture that was quietly dropping something. It is now a
> one-way latch for the life of the process: the first failed write silences the switch,
> and only a restart clears it. The cost is deliberate — a transient blip pages someone
> and stays paged, where before it healed itself — and it is the posture stated above,
> die loudly rather than sit there looking alive, on a capture that is brought back by
> hand anyway. A failed *sync* is unchanged: it is retried, so that half of the switch
> still comes back on its own.

**Ingest failures are invisible by design.** Containing exceptions at the job loop means a
persistently failing ingest looks exactly like a quiet news day — the site stays up, serving
stale data. Logging is the only signal, and a "last successful ingest" surface is the
obvious future work if this ever bites.

**The site now depends on the bucket at read time.** Ingest reading from Spaces trades a
local-disk dependency for a network one, so bucket unavailability stalls ingestion (the site
itself keeps serving from Postgres). Retry-and-log covers it; the working copy on droplet
disk means capture is unaffected either way.

**Byte-faithfulness is the .NET capture's test contract.** It is tested against a local fake
Presto server replaying recorded REST responses and websocket frames drawn from the real
archive, asserting the bytes that land. Capture-first means what arrives is what is written,
so anything the test asserts about structure is over-specification.

> Amended by #57 — 2026-08-14: **the Archive records distinct bodies per series, not
> polls.** A snapshot byte-identical to the newest one already filed in the same series —
> the key's directory, so `rest/games`, `rest/boxscore/<game>`, `rest/standings/<season>`,
> `rest/activity/<game>`, each page of a paged list being a series of its own — is not
> filed again. Measured on 2026-08-12, the schedule was polled 1,439 times and changed six
> times: 1,433 of those objects said only that a poll had happened. A repeat leaves a debug
> line, which is off in production, and nothing else; that is deliberate, because the poll
> cadence is configuration rather than something the provider said, and it is derivable
> from the interval and the next distinct snapshot. Byte-faithfulness is
> untouched, because it is a claim about what is stored and not about how often — every
> stored byte is still exactly what arrived, unparsed and unrewritten. What a reader loses
> is the ability to date a poll that changed nothing, and the log is where that belongs.
> Comparison is against the immediate predecessor only, so a body that returns after
> another is filed again and the sequence of observations survives; a content set would
> quietly rewrite history. Only `rest/` is compared: `wp/` is captured daily and has
> nothing to save, and frame logs are appended to rather than written whole. The
> comparison is seeded from the working copy at startup, so a restart does not file one
> duplicate per series.
>
> One consequence is worth writing down because it is not obvious from the change: a
> tracking row can now be last-written by the boxscore's capped embed rather than by the
> full list. `BoxscoreIngestor` resolves the two prefixes by capture stamp, and until now
> both were filed every pass with the activity's stamp microseconds later, so the full
> list always won. An unchanged activity body — an empty list, or a settled game — is no
> longer filed while a moving boxscore still is, which reverses that. It is harmless only
> because the two carry the same fields for the same activity (#85), and that is now a
> property ingest depends on rather than a coincidence. Compression was the considered alternative and was rejected here
> rather than deferred: it is a 28:1 win precisely *because* of the repetition, so it and
> this are two answers to the same waste — and object count, not bytes, is the constraint
> that binds (#57). One-off cleanup of the duplicates already in the bucket is
> `scripts/archive-dedup.sh`.

**The archive's on-disk layout is now an interface.** Two implementations and two languages
read those keys, so the `rest/…` / `ws/…` key shape and its embedded capture timestamps are
a contract: `IArchiveStore` promises lexicographic key order, and ingest relies on that being
oldest-to-newest so newer snapshots win.
