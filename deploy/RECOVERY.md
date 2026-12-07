# Getting the site back

Read the first section before doing anything. Which thing is broken decides everything
else, and the two failures look similar from the outside.

## What can and cannot be rebuilt

**The Archive can not be.** Every TrackMan event exists once, on a websocket, at the
moment it happens. If the bucket and Homelab's copy both go, the inaugural season's
play-by-play is gone and no procedure in this file brings it back
([ADR-0003](../docs/adr/0003-capture-ingest-boundary-and-a-canonical-bucket.md)).

**The database can be.** Every row in Postgres was derived from an archived payload by
ingest, so the database is reproducible from the Archive by replaying it. The site serves
a half-built database throughout, which is why nightly dumps exist: they do not protect
anything, they just make recovery faster than a rebuild.

**That claim is no longer theory.** It was proved end to end at cutover (#46, 2026-08-05)
by doing the destructive thing on purpose: dump first, stop web, `DROP SCHEMA public
CASCADE`, start web so EF re-migrates and ingest drains the whole bucket prefix. There is
no replay flag and no ingest CLI — an empty `IngestedSnapshots` ledger *is* the trigger.

It took **about four minutes for 5,246 objects**, not the hours this file used to predict.
Take that number as a rate rather than a duration: the Archive grows every game day.
Capture still *polls* the schedule every 60 seconds whether or not anyone is playing, but
since #57 it files a snapshot only when the answer changed — so the tally grows with what
happens rather than with the clock, and a rebuild of a season's worth of it is nearer four
minutes than the arithmetic off the old floor would suggest.

What came back was checked against the provider rather than against our own prior state:

- row counts identical to before the wipe — 32 games, 55 players, 55 batting lines, 13
  pitching lines;
- **all 55 batting and all 13 pitching lines** matching the Presto boxscore field for
  field (AB/R/H/RBI/BB/SO, IP/H/R/ER/BB/SO);
- **all 4 team-game derived totals** matching the provider's own team totals across 14
  categories each — which exercises the play-by-play-derived layer, where 2B/3B/HR/HBP/SB/SF
  come from and where a replay bug would actually hide.

So the honest cost of a lost database is minutes and a spot-check, and the dumps are a
convenience. A lost Archive remains the incident this project is shaped around avoiding.

So: a lost database is an inconvenience with a procedure. A lost Archive is the incident
this project is shaped around avoiding.

## Where the dumps are

`s3://wpbl-stats-archive/backups/wpbl-<UTC timestamp>.dump` — custom-format `pg_dump`
output, written nightly at 03:00 UTC by [`scripts/pg-backup.sh`](../scripts/pg-backup.sh)
from root's crontab on the droplet, and deleted after 14 days by the lifecycle rule in
[`terraform/spaces.tf`](../terraform/spaces.tf). Nothing else under `backups/` and nothing
outside it: that prefix is the only thing in the bucket anything is allowed to delete.

The key that reads and writes them is the read-write Spaces key in `/etc/wpbl/backup.env`,
root-owned and 0600. The web container does not have it and must not: its key is read-only
so that a compromised web process cannot touch the Archive or the backups.

## The drill, and what it proved

[`scripts/pg-restore-drill.sh`](../scripts/pg-restore-drill.sh) fetches the latest dump,
restores it into a scratch database, and renders real pages from it with the same web
image the site is running. It is safe to run any time — it refuses to touch the live
database, and the check container's archive store is an empty directory so ingest cannot
quietly fill the scratch database and flatter the result.

```sh
ssh root@wpbl-stats-1
/opt/wpbl-stats/scripts/pg-restore-drill.sh
```

Run for real on **2026-08-04**, before cutover, against the first nightly dump: 32 games,
55 players and 55 batting lines restored, and the schedule page, both leaderboards, a
boxscore and a team page all rendered out of the restored database. That is the proof
epic #34 asked for — the procedure below is not theoretical.

## Restoring the database, for real

The drill is the rehearsal; this is the performance. It restores *alongside* the live
database and only swaps at the end, so nothing existing is destroyed until the
replacement has been looked at.

```sh
ssh root@wpbl-stats-1
set -a; . /etc/wpbl/backup.env; set +a
export RCLONE_CONFIG_SPACES_TYPE=s3 RCLONE_CONFIG_SPACES_PROVIDER=DigitalOcean \
       RCLONE_CONFIG_SPACES_ENDPOINT="${ARCHIVE_ENDPOINT#https://}" \
       RCLONE_CONFIG_SPACES_ACCESS_KEY_ID="$CAPTURE_SPACES_ACCESS_KEY_ID" \
       RCLONE_CONFIG_SPACES_SECRET_ACCESS_KEY="$CAPTURE_SPACES_SECRET_KEY"

# 1. Pick a dump. Names are UTC timestamps, so the last one is the newest.
rclone lsf "spaces:$ARCHIVE_BUCKET/backups/" | sort | tail -5
rclone copyto "spaces:$ARCHIVE_BUCKET/backups/<chosen>.dump" /var/tmp/restore.dump

# 2. Stop the web container. Ingest lives inside it and would otherwise be writing to
#    the database while it is being replaced. Caddy stays up, so the edge sees a 502
#    from a live origin rather than a dead box.
cd /opt/wpbl-stats
docker compose --env-file /etc/wpbl/wpbl.env -f deploy/docker-compose.prod.yml stop web

# 3. Restore into a new database, not over the old one.
docker exec wpbl-postgres-1 createdb -U wpbl wpbl_restored
docker exec -i wpbl-postgres-1 pg_restore -U wpbl -d wpbl_restored --no-owner < /var/tmp/restore.dump
docker exec wpbl-postgres-1 psql -U wpbl -d wpbl_restored -c 'select count(*) from "Games"'

# 4. Swap. Renaming needs no connections to either database, which is why web is stopped.
docker exec wpbl-postgres-1 psql -U wpbl -d postgres -c 'alter database wpbl rename to wpbl_broken'
docker exec wpbl-postgres-1 psql -U wpbl -d postgres -c 'alter database wpbl_restored rename to wpbl'

# 5. Bring the site back and look at it.
docker compose --env-file /etc/wpbl/wpbl.env -f deploy/docker-compose.prod.yml up -d web
docker exec wpbl-web-1 curl -fsS http://127.0.0.1:8080/health
docker exec wpbl-web-1 curl -fsS http://127.0.0.1:8080/ | head -5
```

Keep `wpbl_broken` until the site has served real traffic for a day, then
`dropdb -U wpbl wpbl_broken`. It costs a few hundred megabytes and it is the only copy of
whatever state caused the incident.

**What happens to the hours between the dump and now:** nothing is lost. The ingest ledger
(`IngestedSnapshots`) is inside the dump, so the restored database knows exactly which
archived snapshots it has already consumed — and ingest, on starting, finds everything
captured since and replays just that. The gap closes by itself within a poll or two.

## Bigger failures

**The droplet is gone.** `terraform apply` builds a replacement (the bucket is
`prevent_destroy` and unaffected), then follow "Once, per box" in
[README.md](README.md), deploy the last good commit, and restore as above. The Archive is
in the bucket, not on the box, so nothing captured is at stake in this case.

**The bucket is gone.** Homelab holds a second copy of the Archive, pulled nightly with a
different key: `$WPBL_DATA_ROOT/backups/wpbl-archive/archive`
([`scripts/archive-pull.sh`](../scripts/archive-pull.sh)). It does *not* hold the database
dumps — it deliberately copies Archive objects only — so recovery here is: recreate the
bucket, push the copy back up with
[`scripts/archive-migrate.sh`](../scripts/archive-migrate.sh), and let ingest rebuild the
database by replay — the same replay measured above, and the remaining reason that script
still exists.

**Homelab is gone.** Three things have this machine as their only durable home — the site's
traffic history past the origin's 30 days, the frozen capture copy that is ADR-0008's sole
witness to the Archive's one recorded gap, and since #115 the edge analytics store, which
is the only record of per-route readership older than Cloudflare's 8 days
([`deploy/ANALYTICS.md`](ANALYTICS.md)). All three live under `$WPBL_DATA_ROOT/wpbl-only/`, and
everything under that directory is copied nightly to the **Vault**: a private Backblaze B2
bucket, encrypted by `rclone crypt` before it leaves the machine
([ADR-0009](../docs/adr/0009-homelab-only-data-leaves-homelab-encrypted.md),
[`scripts/vault-push.sh`](../scripts/vault-push.sh)). Nothing had to be added to a list for
the third one: the directory is the enrolment, which is the whole of why ADR-0009 made the
category a place. Restoring is four steps and no running infrastructure:

```sh
# 1. rclone on the replacement machine. Nothing else is needed to read the Vault — no
#    repo checkout, no .env, no Homelab. The checkout comes later, to rebuild the jobs.
sudo apt-get install rclone

# 2. Four values, all from the password manager, none of which existed on Homelab
#    together. The application key the nightly push used died with the machine and is
#    no loss: it could write and not delete, so it was never the key that reads a
#    disaster back. Typed into the environment, not written to a file.
read -rp   'B2 master keyID: '            B2_ID
read -rsp  'B2 master applicationKey: '   B2_KEY;  echo
read -rsp  'VAULT_CRYPT_PASSWORD: '       CRYPT;   echo
read -rsp  'VAULT_CRYPT_SALT: '           SALT;    echo
read -rp   'Bucket name: '                BUCKET

# 3. The same two remotes scripts/vault-push.sh conjures, built here by hand: `offsite:`
#    is the bucket and `vault:` is the crypt layer over it. rclone will not take a
#    plaintext password in a config, hence `obscure` — which is not the encryption.
export RCLONE_CONFIG_OFFSITE_TYPE=b2 \
       RCLONE_CONFIG_OFFSITE_ACCOUNT="$B2_ID" \
       RCLONE_CONFIG_OFFSITE_KEY="$B2_KEY"
export RCLONE_CONFIG_VAULT_TYPE=crypt \
       RCLONE_CONFIG_VAULT_REMOTE="offsite:$BUCKET" \
       RCLONE_CONFIG_VAULT_PASSWORD="$(rclone obscure "$CRYPT")" \
       RCLONE_CONFIG_VAULT_PASSWORD2="$(rclone obscure "$SALT")"

rclone lsl vault: | head          # names decrypting is the whole chain proved
rclone copy vault: $WPBL_DATA_ROOT/wpbl-only -P

# 4. Then put the machine back the way it was: a checkout, and the wizard, which mints a
#    fresh delete-less application key and rebuilds the cron line and the switch.
git clone https://github.com/Kombuchelada/wpbl-stats.git && cd wpbl-stats
./scripts/wizard-vault.sh
```

**None of that has run yet.** As of 2026-09-05 `scripts/wizard-vault.sh` has not been run:
there is no B2 bucket, no application key and no cron line, so the three trees above still
have exactly one copy each, on one disk. The paragraph is machinery that exists, not a
recovery that has been tested — the first run of the wizard is what makes it true, and the
first passing `cryptcheck` is what makes it believable. Everything already being in
`$WPBL_DATA_ROOT/wpbl-only/` means that run needs no inventory-taking.

**The drill, and why it is unscheduled.** `rclone lsl vault: | head` on any machine with
the two passwords proves the whole chain — B2 reachable, key valid, names decrypting — in
one command, and is worth running by hand when either password is rotated. It is
deliberately not a cron job: the nightly `cryptcheck` in `vault-push.sh` already reads the
Vault back every night, and a second automated reader would only prove the same thing with
the same credentials. What the drill proves that the nightly cannot is that a **human** can
get in, which is exactly the part no schedule can test.

**Both are gone.** Then this file is not the document you need.

## Two things never to do

- **Never add a lifecycle rule without a prefix.** The `backups/` rule is the only
  expiration in the bucket. An unprefixed one would delete the Archive fourteen days at a
  time, quietly, and versioning would only defer it.
- **Never make Homelab's pull a `sync`.** It is a `copy` so that a deletion up here can
  never propagate down there. The scripts say this too, at greater length. The same goes
  for the Vault push, where it would not even fail cleanly: the B2 key it runs with has no
  delete capability, on purpose.
- **Never shorten the Vault's 90-day prior-version window** without reading ADR-0009's
  consequences. Current versions are kept for ever and only *prior* ones expire; those 90
  days are the time allowed to notice a compromised Homelab overwriting good bytes before
  the good bytes go.
